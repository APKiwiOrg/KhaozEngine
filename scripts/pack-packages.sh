#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
package_output=
read_output=false
for argument do
  if [ "$read_output" = true ]; then
    package_output=$argument
    read_output=false
  else
    case "$argument" in
      -o|--output) read_output=true ;;
      -o=*|--output=*) package_output=${argument#*=} ;;
    esac
  fi
done
if [ "$read_output" = true ] || [ -z "$package_output" ]; then
  echo 'pack-packages: specify a package output directory with -o or --output.' >&2
  exit 2
fi
KHAOZ_NATIVE_STAGE=$(python3 -B scripts/resolve-native-stage.py --explicit-only)
export KHAOZ_NATIVE_STAGE
native_domains=$(python3 -B native/scripts/check-native-abi.py --list-domains)
# MSBuild separates property assignments at unescaped semicolons.
native_domains=$(printf '%s' "$native_domains" | sed 's/;/%3B/g')
# MSBuild unsets Configuration on references the solution does not list, so a no-build pack would read Debug outputs.
# https://learn.microsoft.com/dotnet/api/microsoft.build.tasks.assignprojectconfiguration.shouldunsetparentconfigurationandplatform
dotnet pack KhaozEngine.slnx "$@" -p:ShouldUnsetParentConfigurationAndPlatform=false
dotnet pack tools/Coverage.Verify/Coverage.Verify.csproj "$@"
dotnet pack native/KhaozEngine.Native.csproj "$@" \
  -p:KhaozNativeStage="$KHAOZ_NATIVE_STAGE" -p:KhaozNativeDomains="$native_domains"
python3 -B scripts/check-shader-package-graph.py --packed-output "$package_output"
