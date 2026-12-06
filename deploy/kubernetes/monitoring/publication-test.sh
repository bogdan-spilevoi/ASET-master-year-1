#!/usr/bin/env bash
# Sourced by stress-test.sh. Uses its local Auth and Listings URLs.

publish_demo_draft() {
    local url=$1 token=$2 revision=$3
    curl -sS --max-time 20 -o /dev/null -w '%{http_code}' "$url" \
        -H "Authorization: Bearer $token" -H 'Content-Type: application/json' \
        --data "{\"expectedRevision\":$revision}"
}

run_publication_test() {
    local token=$1 photo=$2 draft id stale current draft_url publish_url status

    printf '\n=== Publication revision check ===\n'
    draft=$(upload_test_draft "$token" "$photo")
    id=$(jq -er '.listingId | strings' <<<"$draft")
    stale=$(jq -er '.revision | numbers' <<<"$draft")
    draft_url="$LISTINGS/api/listings/drafts/$id"
    publish_url="$draft_url/publish"

    current=$(jq -nc --argjson rev "$stale" --arg date "$(date -u +%F)" '
        {expectedRevision:$rev,title:"Monitoring demo backpack",description:"Local MOP publication test",
         occurredOn:$date,categoryName:"backpack",broadClass:"bags",traits:["navy","front zipper"],
         latitude:47.173,longitude:27.574}
    ' | curl -fsS --max-time 20 -X PATCH "$draft_url" \
        -H "Authorization: Bearer $token" -H 'Content-Type: application/json' --data-binary @- |
        jq -er '.revision | numbers')

    status=$(publish_demo_draft "$publish_url" "$token" "$stale")
    printf 'Stale publication HTTP %s (expected 409)\n' "$status"
    [[ "$status" == 409 ]] || fail "Stale publication returned $status. Draft ID: $id."

    printf '\n=== Stale publication load ===\n'
    run_load req4xx -d 15s -m POST -H "Authorization: Bearer $token" \
        -H 'Content-Type: application/json' -b "{\"expectedRevision\":$stale}" "$publish_url"

    printf '\n=== Current revision publication ===\n'
    status=$(publish_demo_draft "$publish_url" "$token" "$current")
    printf 'Current publication HTTP %s (expected 204)\n' "$status"
    [[ "$status" == 204 ]] || fail "Current publication returned $status. Draft ID: $id."
    printf 'Published listing ID: %s\n' "$id"
    curl -fsS --max-time 20 "$LISTINGS/api/listings/$id/suggestions" \
        -H "Authorization: Bearer $token" | jq -er '.status | strings | "Suggestions status: \(.)"'
}
