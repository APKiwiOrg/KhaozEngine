#!/bin/sh
set -eu

usage() {
    echo "usage: $0 <rid> <jit|portable|aot|unsupported> <output-dir> [--headless-linux <library-dir> ...]" >&2
    exit 2
}

[ "$#" -ge 3 ] || usage
rid=$1
mode=$2
out=$3
shift 3
if [ "$#" -gt 0 ]; then
    if [ "$1" != "--headless-linux" ] || [ "$#" -lt 2 ]; then
        usage
    fi
    shift
fi
: "${KHAOZ_NATIVE_FEED:?Set the private package feed}"
: "${KHAOZ_NATIVE_VERSION:?Set the exact engine version}"
: "${NUGET_PACKAGES:?Set an isolated NuGet cache}"
smoke_dir=$(CDPATH='' cd -- "$(dirname "$0")" && pwd -P)
mkdir -p "$NUGET_PACKAGES"
entries=$(ls -A "$NUGET_PACKAGES")
[ -z "$entries" ] || { echo "Package smoke requires an empty NuGet cache" >&2; exit 2; }
unset LD_LIBRARY_PATH LD_PRELOAD LD_AUDIT DYLD_LIBRARY_PATH DYLD_FALLBACK_LIBRARY_PATH \
    DYLD_INSERT_LIBRARIES DYLD_FRAMEWORK_PATH DYLD_FALLBACK_FRAMEWORK_PATH

publish() {
    dotnet publish "$smoke_dir/NativeSmoke.csproj" -c Release "$@" -p:RestoreConfigFile="$smoke_dir/nuget.config" -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" \
        --artifacts-path "$out/artifacts" -o "$out/app"
}

case "$mode" in
    jit|unsupported) publish -r "$rid" --self-contained false ;;
    portable) publish --self-contained false ;;
    aot) publish -r "$rid" -p:KhaozNativeSmokeAot=true ;;
    *) echo "Unknown smoke mode: $mode" >&2; exit 2 ;;
esac

mkdir "$out/working"
launch_probe() {
    cd "$out/working" || exit
    if [ "$#" -gt 0 ]; then
        sh "$smoke_dir/check-headless-linux.sh" --loader-cache "$@" || exit
    fi
    case "$rid:$mode" in
        win-x64:aot) exec "$out/app/NativeSmoke.exe" "$rid" "$mode" ;;
        *:aot) exec "$out/app/NativeSmoke" "$rid" "$mode" ;;
        *) exec dotnet "$out/app/NativeSmoke.dll" "$rid" "$mode" ;;
    esac
}
if ! result=$(launch_probe "$@"); then
    printf '%s\n' "$result" >&2
    exit 1
fi
printf '%s\n' "$result"
printf '%s\n' "$result" | tr -d '\r' | grep -Fxq "PASS $rid $mode"
