#!/usr/bin/env bash
# Runs the SmartLost monitoring demo against local Kind.
set -euo pipefail

test_password=${SMARTLOST_TEST_PASSWORD:-}
unset SMARTLOST_TEST_PASSWORD

SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
ROOT=$(CDPATH= cd -- "$SCRIPT_DIR/../../.." && pwd)
AUTH=http://127.0.0.1:15080
LISTINGS=http://127.0.0.1:15082
LIST_URL="$LISTINGS/api/listings?pageIndex=0&pageSize=10"
forward_pids=()
work_dir=''

usage() {
    cat <<'HELP'
SmartLost monitoring demo for local Kind

Usage
  ./deploy/kubernetes/monitoring/stress-test.sh [MODE] [OPTIONS]

Modes
  all          Run reads, publication, violation and AI in sequence. Default.
  reads        Load the public Listings query and report response counts and p50/p95.
  publication  Check a stale revision returns 409, load that path, then publish
               the current revision with 204. Leaves one demo listing published.
  violation    Test a simulated stale commit and the Prometheus alert in fixtures.
  ai           Queue one Qwen job and one DINO job per draft. Reports the first
               result or retry error for each job and removes the temporary drafts.

Options
  -h, --help     Show this help and exit. The help command also works.
  --email EMAIL  Local account for all, publication or ai. Prompts when omitted.
  --photo FILE   PNG or JPEG for all, publication or ai.
                 Default is ../tests/img1.png relative to the repository root.
  --requests N   Send exactly N read requests in reads or all.
                 Default read load runs for 15 seconds.
  --drafts N     Number of AI drafts for all or ai. Range 1 to 20, default 3.

Examples from the repository root
  ./deploy/kubernetes/monitoring/stress-test.sh all
  ./deploy/kubernetes/monitoring/stress-test.sh reads --requests 500
  ./deploy/kubernetes/monitoring/stress-test.sh publication
  ./deploy/kubernetes/monitoring/stress-test.sh violation
  ./deploy/kubernetes/monitoring/stress-test.sh ai --drafts 5

Setup
  Live modes need local Kind, curl and jq. The launcher starts missing API forwards
  with kubectl. Read and publication load use Bombardier at up to 20 requests
  per second. Publication load runs for 15 seconds. Violation uses .NET and Docker.
  Publication and AI prompt for a password unless SMARTLOST_TEST_PASSWORD is set.
  Run ./k8s.sh ui grafana to open the dashboard if its forward has closed.
  http://localhost:3000/d/smartlost-monitoring/smartlost-monitoring

Where to watch
  reads        HTTP traffic and persistence > API requests per second.
  publication  HTTP error rate spikes on Listings 4xx. The validated series
               rises under Publication verification > Publication verdict totals.
  violation    Look for the passing monitor test and promtool SUCCESS in Terminal.
  ai           Publishing and external AI > AI calls by outcome and
               Qwen and DINO call p95. The p95 panel shows successful calls.
HELP
}

fail() { printf 'Error: %s\n' "$*" >&2; exit 1; }
need() { command -v "$1" >/dev/null 2>&1 || fail "Required command not found: $1"; }

cleanup() {
    local pid
    for pid in "${forward_pids[@]:-}"; do
        if [[ -n "$pid" ]]; then
            kill "$pid" 2>/dev/null || true
            wait "$pid" 2>/dev/null || true
        fi
    done
    if [[ -n "$work_dir" ]]; then
        rm -rf -- "$work_dir"
    fi
}

ensure_forward() {
    local service=$1 port=$2 probe_url=$3 pid attempt
    if curl -fsS --max-time 2 -o /dev/null "$probe_url" 2>/dev/null; then
        return
    fi

    need kubectl
    kubectl --context kind-smartlost-local -n smartlost port-forward \
        --address 127.0.0.1 --pod-running-timeout=10s "svc/$service" "$port:80" \
        >"$work_dir/$service.log" 2>&1 &
    pid=$!
    forward_pids+=("$pid")

    for attempt in {1..16}; do
        if curl -fsS --max-time 1 -o /dev/null "$probe_url" 2>/dev/null; then
            return
        fi
        kill -0 "$pid" 2>/dev/null || break
        sleep 0.25
    done

    cat "$work_dir/$service.log" >&2
    fail "$service is unavailable on port $port. Check ./k8s.sh status."
}

run_load() {
    local expected=$1 result
    shift
    result=$(bombardier -c 4 -r 20 -l -p result -o json "$@")
    jq -er '
        .result
        | ([.req1xx, .req2xx, .req3xx, .req4xx, .req5xx, .others] | add) as $total
        | "Requests: \($total)  2xx: \(.req2xx)  4xx: \(.req4xx)  5xx: \(.req5xx)  Other: \(.req1xx + .req3xx + .others)",
          "p50: \(.latency.percentiles["50"] / 1000) ms  p95: \(.latency.percentiles["95"] / 1000) ms"
    ' <<<"$result"
    jq -e --arg expected "$expected" '
        .result | ([.req1xx, .req2xx, .req3xx, .req4xx, .req5xx, .others] | add) as $total
        | $total > 0 and .[$expected] == $total
    ' <<<"$result" >/dev/null || fail "Unexpected response classes in the load test (expected ${expected#req})."
}

mode=all
case "${1:-}" in
    -h|--help|help) usage; exit 0 ;;
    ''|--*) ;;
    *) mode=$1; shift ;;
esac
case "$mode" in
    all|reads|publication|violation|ai) ;;
    *) usage >&2; fail "Unknown test: $mode" ;;
esac

email=''
photo="$ROOT/../tests/img1.png"
read_limit=(-d 15s)
ai_drafts=3
while [[ $# -gt 0 ]]; do
    case "$1" in
        -h|--help) usage; exit 0 ;;
        --email|--photo)
            [[ "$mode" == all || "$mode" == publication || "$mode" == ai ]] || fail "$1 is a publication and AI option."
            [[ $# -ge 2 && -n "$2" && "$2" != --* ]] || fail "Missing value for $1."
            if [[ "$1" == --email ]]; then email=$2; else photo=$2; fi
            shift 2 ;;
        --requests)
            [[ "$mode" == all || "$mode" == reads ]] || fail '--requests applies to reads and all.'
            [[ "${2:-}" =~ ^[1-9][0-9]*$ ]] || fail '--requests requires a positive integer.'
            read_limit=(-n "$2")
            shift 2 ;;
        --drafts)
            [[ "$mode" == all || "$mode" == ai ]] || fail '--drafts is an AI option.'
            [[ "${2:-}" =~ ^([1-9]|1[0-9]|20)$ ]] || fail '--drafts requires an integer from 1 to 20.'
            ai_drafts=$2
            shift 2 ;;
        *) fail "Unknown option: $1" ;;
    esac
done

if [[ "$mode" == all || "$mode" == violation ]]; then
    need dotnet
    need docker
fi

if [[ "$mode" != violation ]]; then
    need curl
    need jq
    if [[ "$mode" != ai ]]; then
        need bombardier
    fi
    work_dir=$(mktemp -d "${TMPDIR:-/tmp}/smartlost-stress.XXXXXX")
    trap cleanup EXIT
    trap 'exit 130' INT
    trap 'exit 143' TERM
fi

if [[ "$mode" == all || "$mode" == publication || "$mode" == ai ]]; then
    [[ -f "$photo" && -r "$photo" ]] || fail "Photo is unreadable: $photo. Pass --photo with a PNG or JPEG."
    ensure_forward auth-service 15080 "$AUTH/openapi/v1.json"
fi

if [[ "$mode" != violation ]]; then
    ensure_forward listings-service 15082 "$LIST_URL"
    printf 'Grafana: http://localhost:3000/d/smartlost-monitoring/smartlost-monitoring\n'
fi

if [[ "$mode" == all || "$mode" == reads ]]; then
    printf '\n=== Listings read load ===\n'
    run_load req2xx "${read_limit[@]}" "$LIST_URL"
fi

if [[ "$mode" == all || "$mode" == publication || "$mode" == ai ]]; then
    source "$SCRIPT_DIR/test-api.sh"
    token=$(authenticate_test_account "$email" "$test_password")
    unset test_password
fi

if [[ "$mode" == all || "$mode" == publication ]]; then
    source "$SCRIPT_DIR/publication-test.sh"
    run_publication_test "$token" "$photo"
fi

if [[ "$mode" == all || "$mode" == violation ]]; then
    printf '\n=== Controlled MOP violation and alert ===\n'
    dotnet test "$ROOT/tests/Listings/SmartLost.ListingsService.UnitTests" \
        --filter FullyQualifiedName~StaleCommitTriggersAViolation
    docker run --rm -v "$SCRIPT_DIR:/rules:ro" -w /rules \
        --entrypoint /bin/promtool prom/prometheus:v3.13.5 test rules publication-rules.test.yml
fi

if [[ "$mode" == all || "$mode" == ai ]]; then
    source "$SCRIPT_DIR/ai-test.sh"
    run_ai_test "$token" "$photo" "$ai_drafts"
fi
