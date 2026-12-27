#!/usr/bin/env bash
# Runs the Windows dotnet.exe from WSL. Usage: dev.sh test [class] | build | check | run | publish [Configuration]
set -euo pipefail
cd "$(dirname "$0")/.."

# cmd.exe refuses a \\wsl.localhost working folder, so ask from the Windows drive.
local_app_data=$(cd /mnt/c && cmd.exe /c 'echo %LOCALAPPDATA%' | tr -d '\r')
out="$local_app_data\\Temp\\XboxBridge-build"
app=(src/XboxBridge.App/XboxBridge.App.csproj --artifacts-path "$out\\app" -p:Platform=x64)

run_tests() {
    local args=(tests/XboxBridge.Tests/XboxBridge.Tests.csproj --artifacts-path "$out\\test" -p:Platform=x64)
    if [[ -n ${1:-} ]]; then
        args+=(--filter "ClassName~$1")
    fi
    dotnet.exe test "${args[@]}"
}

build_app() {
    dotnet.exe build "${app[@]}"
}

# The release workflow publishes with the same settings.
publish_app() {
    local folder="$out\\publish"
    rm -rf "$(wslpath "$folder")"
    dotnet.exe publish "${app[@]}" -c "${1:-Release}" -p:PublishProfile=win-x64 \
        -p:DebugType=none -p:DebugSymbols=false -o "$folder"
    echo "Published to $folder"
}

case ${1:-} in
    test) run_tests "${2:-}" ;;
    build) build_app ;;
    check)
        log=$(mktemp)
        trap 'rm -f "$log"' EXIT
        build_app >"$log" 2>&1 &
        build_pid=$!
        status=0
        run_tests || status=1
        wait "$build_pid" || status=1
        cat "$log"
        exit "$status"
        ;;
    run)
        build_app
        # A Windows path to a folder: a debug build then keeps away from the real library and Xbox app.
        if [[ -n ${XBOXBRIDGE_TEST_ROOT:-} ]]; then
            export WSLENV="XBOXBRIDGE_TEST_ROOT:XBOXBRIDGE_TEST_NO_XBOX_APP:${WSLENV:-}"
        fi
        dotnet.exe run --no-build --project "${app[@]}"
        ;;
    publish) publish_app "${2:-}" ;;
    *)
        echo "usage: $0 test [class] | build | check | run | publish [Configuration]" >&2
        exit 2
        ;;
esac
