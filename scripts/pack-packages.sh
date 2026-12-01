#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
native_stage=$(python3 -B scripts/resolve-native-stage.py --explicit-only)
native_domains=$(python3 -B native/scripts/check-native-abi.py --list-domains)
# MSBuild separates property assignments at unescaped semicolons.
native_domains=$(printf '%s' "$native_domains" | sed 's/;/%3B/g')
dotnet pack KhaozEngine.slnx "$@"
dotnet pack tools/Coverage.Verify/Coverage.Verify.csproj "$@"
dotnet pack native/KhaozEngine.Native.csproj "$@" \
  -p:KhaozNativeStage="$native_stage" -p:KhaozNativeDomains="$native_domains"
