#!/usr/bin/env bash
# Shared local Auth and Listings calls for the monitoring demos.

authenticate_test_account() {
    local email=$1 password=$2 token
    if [[ -z "$email" ]]; then
        IFS= read -r -p 'SmartLost test email: ' email </dev/tty || fail 'Pass --email with a local test account.'
        [[ -n "$email" ]] || fail 'A local test account is required.'
    fi
    if [[ -z "$password" ]]; then
        IFS= read -rs -p "Password for $email: " password </dev/tty || fail 'Could not read the password.'
        printf '\n' >&2
    fi
    if ! token=$(printf '%s' "$password" |
        jq -Rs --arg email "$email" '{email:$email,password:.}' |
        curl -fsS --max-time 20 "$AUTH/api/auth/login" \
            -H 'Content-Type: application/json' --data-binary @- |
        jq -er '.accessToken | strings | select(length > 0)'); then
        fail "Sign-in failed for $email. Use the credentials for a working local SmartLost account."
    fi
    printf 'Signed in as %s\n' "$email" >&2
    printf '%s\n' "$token"
}

upload_test_draft() {
    local token=$1 photo=$2
    # Quote the filename for curl's multipart parser, including embedded quotes.
    photo=${photo//\\/\\\\}
    photo=${photo//\"/\\\"}
    curl -fsS --max-time 30 "$LISTINGS/api/listings/drafts" \
        -H "Authorization: Bearer $token" -F 'type=Lost' -F "photo=@\"$photo\""
}
