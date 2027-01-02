#!/usr/bin/env bash
set -euo pipefail

usage() {
    printf 'Usage: %s {start|stop|status}\n' "${0##*/}"
}

if [[ $# -ne 1 ]]; then
    usage >&2
    exit 2
fi

operation=$1
case "$operation" in
    start) target=Running ;;
    stop) target=Stopped ;;
    status) ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; exit 2 ;;
esac

for tool in az jq; do
    command -v "$tool" >/dev/null || { printf 'Install %s first.\n' "$tool" >&2; exit 1; }
done
if [[ "$operation" == start ]]; then
    command -v curl >/dev/null || { printf 'Install curl first.\n' >&2; exit 1; }
fi

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
configuration=${SMARTLOST_AZURE_WORKLOAD_CONFIG:-"$script_dir/workloads/staging.tfvars.json"}
if [[ ! -r "$configuration" ]]; then
    printf 'Staging workload inputs are missing at %s.\n' "$configuration" >&2
    exit 1
fi

scope=$(jq -er '
    [.subscription_id, .environment_name]
    | if (.[0] | type == "string" and test("^[0-9a-fA-F-]{36}$"))
         and (.[1] | type == "string" and test("^[A-Za-z0-9-]+$"))
      then @tsv
      else error("Expected subscription_id and environment_name in the staging workload inputs")
      end
' "$configuration")
IFS=$'\t' read -r subscription environment <<< "$scope"
group=rg-smartlost-staging
environment_id="/subscriptions/$subscription/resourceGroups/$group/providers/Microsoft.App/managedEnvironments/$environment"

list_apps() {
    az containerapp list --subscription "$subscription" --resource-group "$group" --only-show-errors \
        --query '[].{id:id,name:name,environment:properties.environmentId || properties.managedEnvironmentId,status:properties.runningStatus,fqdn:properties.configuration.ingress.fqdn,maxReplicas:properties.template.scale.maxReplicas}' \
        --output json |
        jq -ce --arg environment "$environment_id" '
            map(select((.name | startswith("smartlost-stg-"))
                and ((.environment // "" | ascii_downcase) == ($environment | ascii_downcase))))
            | if length == 0 then error("No SmartLost Container Apps found in the configured staging environment") else . end
            | map(. + {phase: (
                if .name == "smartlost-stg-web" then "frontend"
                elif .name == "smartlost-stg-rabbitmq" or .name == "smartlost-stg-redis" then "dependencies"
                else "services"
                end
            )})
        '
}

show_status() {
    local apps name id status limit revisions health replicas
    apps=$(list_apps)
    printf 'APP\tAPP STATUS\tREVISION HEALTH\tREPLICAS\tLATEST MAX\n'
    while IFS=$'\t' read -r name id status limit; do
        if ! revisions=$(az rest --method get --subscription "$subscription" --only-show-errors \
            --url "https://management.azure.com$id/revisions?api-version=2025-07-01" |
            jq -ce '[.value[] | select(.properties.active) | .properties]'); then
            printf '%s\t%s\tUnknown\t?\t%s\n' "$name" "$status" "$limit"
            continue
        fi

        IFS=$'\t' read -r health replicas <<< "$(jq -r '
            [if length == 0 then "No active revision"
             elif any(.[]; .healthState == "Unhealthy" or .runningState == "Degraded" or .runningState == "Failed") then "Unhealthy"
             elif all(.[]; .healthState == "Healthy") then "Healthy"
             else "Pending" end, (map(.replicas // 0) | add // 0)]
            | @tsv
        ' <<< "$revisions")"
        printf '%s\t%s\t%s\t%s\t%s\n' "$name" "$status" "$health" "$replicas" "$limit"

        if [[ "$limit" =~ ^[0-9]+$ && "$replicas" =~ ^[0-9]+$ ]] && (( replicas > limit )); then
            printf '%s has more active replicas than its latest revision limit (%s > %s). Check revision health and Container Apps system logs.\n' \
                "$name" "$replicas" "$limit" >&2
        fi
    done < <(jq -r 'sort_by(.name)[] | [.name, .id, (.status // "Unknown"), (.maxReplicas // "?")] | @tsv' <<< "$apps")
}

wait_for_phase() {
    local phase=$1 state=$2 apps deadline=$((SECONDS + 240))
    while true; do
        apps=$(list_apps | jq -c --arg phase "$phase" 'map(select(.phase == $phase))') || return 1
        if jq -e --arg state "$state" '
            all(.[]; .status == $state or ($state == "Settled" and (.status == "Running" or .status == "Stopped")))
        ' <<< "$apps" >/dev/null; then
            printf '%s\n' "$apps"
            return
        fi

        if (( SECONDS >= deadline )); then
            printf 'Timed out waiting for %s to reach %s.\n' "$phase" "$state" >&2
            jq -r '.[] | [.name, (.status // "Unknown")] | @tsv' <<< "$apps" >&2
            return 1
        fi
        sleep 5
    done
}

change_phase() {
    local phase=$1 apps name id status
    apps=$(wait_for_phase "$phase" Settled)
    while IFS=$'\t' read -r name id status; do
        if [[ "$status" == "$target" ]]; then
            printf '%s is already %s.\n' "$name" "$target"
            continue
        fi
        printf 'Requesting %s for %s.\n' "$operation" "$name"
        az rest --method post --subscription "$subscription" --only-show-errors --output none \
            --url "https://management.azure.com$id/$operation?api-version=2025-07-01"
    done < <(jq -r '.[] | [.name, .id, .status] | @tsv' <<< "$apps")
    wait_for_phase "$phase" "$target" >/dev/null
}

case "$operation" in
    status) show_status ;;
    start)
        fqdn=$(list_apps | jq -er '
            .[] | select(.name == "smartlost-stg-web") | .fqdn
            | select(type == "string" and test("^smartlost-stg-web\\.[a-z0-9.-]+\\.azurecontainerapps\\.io$"))
        ')
        change_phase dependencies
        change_phase services
        change_phase frontend
        printf 'Checking the frontend and Listings API.\n'
        for endpoint in /healthz /api/categories; do
            curl --fail --silent --show-error --output /dev/null --connect-timeout 5 --max-time 25 \
                --retry 8 --retry-max-time 120 "https://$fqdn$endpoint"
        done
        printf 'Staging is ready at https://%s\n' "$fqdn"
        ;;
    stop)
        change_phase frontend
        change_phase services
        change_phase dependencies
        printf 'Staging Container Apps are stopped.\n'
        ;;
esac
