#!/bin/sh
set -eu

[ "$#" -eq 3 ] || { echo "usage: $0 <rid> <jit|portable|aot|unsupported> <output-dir>" >&2; exit 2; }
rid=$1
mode=$2
out=$3
: "${KHAOZ_NATIVE_FEED:?Set the private package feed}"
: "${KHAOZ_NATIVE_VERSION:?Set the exact engine version}"
: "${NUGET_PACKAGES:?Set an isolated NuGet cache}"
project="$(dirname "$0")/NativeSmoke.csproj"

case "$mode" in
    jit|unsupported) set -- -r "$rid" --self-contained false ;;
    portable) set -- --self-contained false ;;
    aot) set -- -r "$rid" -p:KhaozNativeSmokeAot=true ;;
    *) echo "Unknown smoke mode: $mode" >&2; exit 2 ;;
esac

dotnet publish "$project" -c Release "$@" -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" \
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
