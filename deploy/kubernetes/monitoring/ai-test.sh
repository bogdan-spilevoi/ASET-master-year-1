#!/usr/bin/env bash
# Sourced by stress-test.sh. Uses the real Listings -> Matching draft analysis flow.

run_ai_test() (
    local token=$1 photo=$2 draft_count=$3 draft id operation status index report waiting deadline
    local -a drafts=() previous=()

    cleanup_ai_drafts() {
        local draft_id
        for draft_id in "${drafts[@]:-}"; do
            [[ -n "$draft_id" ]] || continue
            curl -fsS --max-time 5 -o /dev/null -X DELETE "$LISTINGS/api/listings/drafts/$draft_id" \
                -H "Authorization: Bearer $token" ||
                printf 'Could not remove temporary AI draft %s.\n' "$draft_id" >&2
        done
    }

    trap cleanup_ai_drafts EXIT
    trap 'exit 130' INT
    trap 'exit 143' TERM

    printf '\n=== AI inference load ===\n'
    printf 'Queuing %s Qwen jobs and %s DINO jobs through Matching.\n' "$draft_count" "$draft_count"
    for ((index = 0; index < draft_count; index++)); do
        draft=$(upload_test_draft "$token" "$photo")
        id=$(jq -er '.listingId | strings | select(length > 0)' <<<"$draft")
        drafts+=("$id")
        previous+=('')

        for operation in traits embedding; do
            status=$(curl -sS --max-time 20 -o /dev/null -w '%{http_code}' -X POST \
                "$LISTINGS/api/listings/drafts/$id/$operation" -H "Authorization: Bearer $token")
            [[ "$status" == 202 ]] || fail "Could not queue $operation for draft $id (HTTP $status)."
        done
        printf 'Draft %s accepted both jobs.\n' "$((index + 1))"
    done

    printf 'Watching for the first outcome of each job for up to 150 seconds.\n'
    deadline=$((SECONDS + 150))
    while :; do
        waiting=0
        for index in "${!drafts[@]}"; do
            report=$(curl -fsS --max-time 10 "$LISTINGS/api/listings/drafts/${drafts[$index]}/analysis" \
                -H "Authorization: Bearer $token" | jq -ec '
                    [{model:"Qwen", state:.traits.state, error:.traits.errorCode},
                     {model:"DINO", state:.embedding.state, error:.embedding.errorCode}]
                    | select(all(.[]; (.state | type) == "string"))
                ')
            if [[ "$report" != "${previous[$index]}" ]]; then
                printf 'Draft %s — ' "$((index + 1))"
                jq -r 'map("\(.model) \(.state)\(if .error then " (" + .error + ")" else "" end)") | join(" | ")' <<<"$report"
                previous[$index]="$report"
            fi
            if ! jq -e 'all(.[]; .state == "Ready" or .state == "Failed" or .error != null)' <<<"$report" >/dev/null; then
                waiting=$((waiting + 1))
            fi
        done

        if [[ "$waiting" == 0 ]]; then
            printf 'All drafts reported a result or an error.\n'
            break
        fi
        if (( SECONDS >= deadline )); then
            printf '%s draft(s) still waiting when the observation window ended.\n' "$waiting"
            break
        fi
        sleep 3
    done

    printf 'In Grafana, check Publishing and external AI for AI calls by outcome and Qwen and DINO call p95.\n'
)
