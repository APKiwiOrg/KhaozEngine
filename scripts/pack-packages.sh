#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
native_stage=$(python3 -B scripts/resolve-native-stage.py --explicit-only)
native_domains=$(python3 -B native/scripts/check-native-abi.py --list-domains)
dotnet pack KhaozEngine.slnx "$@"
dotnet pack tools/Coverage.Verify/Coverage.Verify.csproj "$@"
KhaozNativeDomains=$native_domains dotnet pack native/KhaozEngine.Native.csproj "$@" -p:KhaozNativeStage="$native_stage"
