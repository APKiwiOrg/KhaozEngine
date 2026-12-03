#!/usr/bin/env bash
set -euo pipefail

mode=${1:?Pass restore or repeat}
out=${2:?Pass an absolute output directory}
: "${RID:?Set the packaged RID}"
: "${KHAOZ_NATIVE_VERSION:?Set the exact engine version}"
: "${KHAOZ_NATIVE_FEED:?Set the private package feed}"

if [[ "$mode" != restore && "$mode" != repeat ]]; then
    echo "Unknown physics trace mode: $mode" >&2
    exit 2
fi
if [[ "$mode" == repeat && ( "${GITHUB_EVENT_NAME:-}" != workflow_dispatch || "${RUNNER_ENVIRONMENT:-}" != github-hosted ) ]]; then
    echo "Repeated physics trials require a manual dispatch on a GitHub-hosted runner." >&2
    exit 2
fi

root=$(cd "$(dirname "$0")/../.." && pwd -P)
export NUGET_PACKAGES="$out/cache"
unset KhaozNativeLibPath LD_LIBRARY_PATH LD_PRELOAD LD_AUDIT DYLD_LIBRARY_PATH \
    DYLD_FALLBACK_LIBRARY_PATH DYLD_INSERT_LIBRARIES DYLD_FRAMEWORK_PATH DYLD_FALLBACK_FRAMEWORK_PATH
mkdir "$out"
dotnet publish "$root/tools/PhysicsTrace" -c Release -r "$RID" --self-contained false \
    -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" -p:RestoreConfigFile="$root/native/smoke/nuget.config" \
    --artifacts-path "$out/build" -o "$out/app"

case "$RID" in
    osx-arm64) library=libkhaoz_native.dylib ;;
    win-x64) library=khaoz_native.dll ;;
    linux-x64|linux-arm64) library=libkhaoz_native.so ;;
    *) echo "Unsupported physics trace RID: $RID" >&2; exit 2 ;;
esac
asset="$out/app/runtimes/$RID/native/$library"
if [[ ! -f "$asset" ]]; then asset="$out/app/$library"; fi
cmp "$asset" "$NUGET_PACKAGES/khaozengine.native/$KHAOZ_NATIVE_VERSION/runtimes/$RID/native/$library"
trace="$out/app/PhysicsTrace.dll"
recipe="$out/app/ordered-world.bin"
cd "$out"

run_trace() {
    local name=$1 workers=$2
    shift 2
    dotnet "$trace" run --fixture "$recipe" --workers "$workers" --output "$out/$name.json" "$@"
}

run_trace single-restore single --restore-tick 32
if [[ "$mode" == repeat ]]; then
    run_trace single-1 single
    run_trace single-2 single
    run_trace bounded-1 bounded
    run_trace bounded-2 bounded
    run_trace bounded-restore bounded --restore-tick 32
    comparison_status=0
    for trial in single-1 single-2 bounded-1 bounded-2 bounded-restore; do
        printf 'Compare %s with single-restore\n' "$trial"
        dotnet "$trace" compare "$out/single-restore.json" "$out/$trial.json" || comparison_status=1
    done
    if [[ "$comparison_status" != 0 ]]; then exit "$comparison_status"; fi
fi

python=python3
if [[ "${RUNNER_OS:-}" == Windows ]]; then python=python; fi
"$python" -B "$root/native/scripts/check-physics-traces.py" write "$out/single-restore.json" "$out/$RID.hashes"
