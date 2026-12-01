#!/bin/sh
set -eu

[ "$#" -eq 3 ] || { echo "usage: $0 <rid> <jit|aot|unsupported> <output-dir>" >&2; exit 2; }
rid=$1
mode=$2
out=$3
: "${KHAOZ_NATIVE_FEED:?Set the private package feed}"
: "${KHAOZ_NATIVE_VERSION:?Set the exact engine version}"
: "${NUGET_PACKAGES:?Set an isolated NuGet cache}"
smoke=$(CDPATH='' cd -- "$(dirname "$0")" && pwd -P)
mkdir -p "$NUGET_PACKAGES"
entries=$(ls -A "$NUGET_PACKAGES")
[ -z "$entries" ] || { echo "Package smoke requires an empty NuGet cache" >&2; exit 2; }
unset LD_LIBRARY_PATH LD_PRELOAD LD_AUDIT DYLD_LIBRARY_PATH DYLD_FALLBACK_LIBRARY_PATH \
    DYLD_INSERT_LIBRARIES DYLD_FRAMEWORK_PATH DYLD_FALLBACK_FRAMEWORK_PATH

case "$mode" in
    jit|unsupported) set -- --self-contained false ;;
    aot) set -- -p:KhaozNativeSmokeAot=true ;;
    *) echo "Unknown smoke mode: $mode" >&2; exit 2 ;;
esac

dotnet publish "$smoke/NativeSmoke.csproj" -c Release -r "$rid" "$@" \
    -p:RestoreConfigFile="$smoke/nuget.config" -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" \
    --artifacts-path "$out/artifacts" -o "$out/app"
mkdir "$out/working"
case "$rid:$mode" in
    win-x64:aot) set -- "$out/app/NativeSmoke.exe" ;;
    *:aot) set -- "$out/app/NativeSmoke" ;;
    *) set -- dotnet "$out/app/NativeSmoke.dll" ;;
esac
if ! result=$(cd "$out/working" && "$@" "$rid" "$mode"); then
    printf '%s\n' "$result" >&2
    exit 1
fi
printf '%s\n' "$result"
printf '%s\n' "$result" | tr -d '\r' | grep -Fxq "PASS $rid $mode"
