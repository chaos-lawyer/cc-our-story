#!/usr/bin/env bash
# Each suite gets a fresh loopback port, account pair, key ring, SQLite database and backups.
set -euo pipefail
cd "$(dirname "$0")/../.."
run_dir=$(mktemp -d "${TMPDIR:-/tmp}/ourstory-mobile.XXXXXXXX")
server=
stop_server() {
    if [[ -n "$server" ]]; then
        kill "$server" 2>/dev/null || true
        wait "$server" || true
        server=
    fi
}
cleanup_mobile_instance() {
    stop_server
    rm -r -- "$run_dir"
}
trap cleanup_mobile_instance EXIT
trap 'exit 130' INT TERM
dotnet build OurStory.sln -c Release --nologo -m:1
web=$PWD/src/OurStory.Web
export OURSTORY_TEST_HAS_FONTS=1
for font in heart han4e00 han5600 han5e00 han6600 han6e00 han7600 han7e00 han8600 han8e00 han9600 other; do
    if [[ ! -f "$web/Fonts/$font.woff2" ]]; then OURSTORY_TEST_HAS_FONTS=0; break; fi
done
export OURSTORY_TEST_URL OURSTORY_TEST_DATA OURSTORY_TEST_LOG CC_MOBILE_LOAD
run_case() {
    local suite=$1 size=$2 port enabled=true
    if [[ "$suite" == fallback ]]; then enabled=false; fi
    mkdir -p "$run_dir/$suite"
    OURSTORY_TEST_DATA="$run_dir/$suite/bench-$size"
    OURSTORY_TEST_LOG="$run_dir/$suite/bench-$size.log"
    CC_MOBILE_LOAD=$size
    echo "Running $suite ($size)"
    (
        cd "$web"
        local test_key= test_secret=
        if [[ "$suite" == weather ]]; then test_key=mobiletest; test_secret=not-a-key; fi
        exec env -i OURSTORY_CAIYUN_APP_KEY="$test_key" OURSTORY_CAIYUN_APP_SECRET="$test_secret" HOME="$HOME" PATH="$PATH" ASPNETCORE_URLS=http://127.0.0.1:0 \
            OURSTORY_DATA_DIR="$OURSTORY_TEST_DATA" OURSTORY_BACKUP_DIR="$OURSTORY_TEST_DATA/backups" \
            Mobile__Navigation="$enabled" Mobile__Editor="$enabled" Mobile__Picker="$enabled" \
            OURSTORY_SYNOLOGY_URL=http://127.0.0.1:19999 dotnet bin/Release/net10.0/OurStory.Web.dll
    ) > "$OURSTORY_TEST_LOG" 2>&1 &
    server=$!
    for _ in {1..200}; do
        port=$(sed -n 's/.*Now listening on: http:\/\/127\.0\.0\.1:\([0-9]*\).*/\1/p' "$OURSTORY_TEST_LOG" | head -1)
        if [[ -n "$port" ]]; then break; fi
        if ! kill -0 "$server" 2>/dev/null; then break; fi
        sleep 0.15
    done
    if [[ -z "$port" ]]; then
        grep -v '口令' "$OURSTORY_TEST_LOG" | tail -20 >&2
        exit 1
    fi
    OURSTORY_TEST_URL=http://127.0.0.1:$port
    if [[ $size != 0 ]]; then
        CC_MOBILE_EMPTY_SITE="$OURSTORY_TEST_DATA" dotnet test tests/OurStory.Tests -c Release --no-build \
            --filter 'FullyQualifiedName~MobileMemoryBaseline' --logger 'console;verbosity=detailed'
    fi
    if [[ "$suite" == privacy || "$suite" == diaries || "$suite" == moment-week || "$suite" == collections ]]; then
        cp "$web/wwwroot/assets/icons/icon-192.png" "$OURSTORY_TEST_DATA/uploads/example.png"
    fi
    node "tests/mobile/$suite.cjs"
    stop_server
}
if (( $# == 0 )); then set -- navigation nav-sync editor photos upload privacy account interactions notifications fallback home agenda letters stickers skins weather care couple diaries checklist checklist-plans moment-week collections tree calendar together pacts pact-care plans games; fi
for name in "$@"; do
    case "$name" in
        performance) for count in 0 100 1000; do run_case performance "$count"; done ;;
        photos|privacy) run_case "$name" 100 ;;
        navigation|nav-sync|editor|upload|account|interactions|notifications|fallback|home|agenda|letters|stickers|skins|weather|care|couple|diaries|checklist|checklist-plans|moment-week|collections|tree|calendar|together|pacts|pact-care|plans|games) run_case "$name" 0 ;;
        *) echo "Unknown suite $name" >&2; exit 2 ;;
    esac
done
