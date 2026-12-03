#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
KHAOZ_NATIVE_STAGE=$(python3 -B scripts/resolve-native-stage.py --explicit-only)
export KHAOZ_NATIVE_STAGE
native_domains=$(python3 -B native/scripts/check-native-abi.py --list-domains)
# MSBuild separates property assignments at unescaped semicolons.
native_domains=$(printf '%s' "$native_domains" | sed 's/;/%3B/g')
dotnet pack KhaozEngine.slnx "$@"
dotnet pack tools/Coverage.Verify/Coverage.Verify.csproj "$@"
dotnet pack native/KhaozEngine.Native.csproj "$@" \
  -p:KhaozNativeStage="$KHAOZ_NATIVE_STAGE" -p:KhaozNativeDomains="$native_domains"
