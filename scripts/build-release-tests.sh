#!/bin/sh
# Release test setup shared by local development, ordinary CI and native GPU CI.
# Only the outside-solution renderer tooling suite owns verifier process tests.
# Build its executable prerequisite after that suite, without a reverse project reference.
set -eu
cd "$(dirname "$0")/.."
target=${1:-KhaozEngine.slnx}
if [ "$#" -gt 0 ]; then shift; fi
explicit_path=false
for argument do
  case "$argument" in
    [-/][pP]:*|[-/][pP][rR][oO][pP][eE][rR][tT][yY]:*|--[pP][rR][oO][pP][eE][rR][tT][yY]:*)
      properties=$(printf '%s' "${argument#*:}" | tr '[:upper:],' '[:lower:];')
      case ";$properties" in *';khaoznativelibpath='*) explicit_path=true ;; esac
      ;;
  esac
done
if [ "$explicit_path" = false ] && [ -z "${KhaozNativeLibPath:-}" ] && [ -d native ]; then
  python=python3
  if [ "${OS:-}" = Windows_NT ]; then python=python; fi
  if world_data=$("$python" -B scripts/world_data_projects.py "$target"); then
    resolve_stage() {
      if [ "${GITHUB_ACTIONS:-}" != true ]; then set -- "$@" --allow-local-build; fi
      if [ -n "$world_data" ]; then
        set -- "$@" --world-data
        if [ "${GITHUB_ACTIONS:-}" = true ]; then set -- "$@" --allow-ci-build; fi
      fi
      "$python" -B scripts/resolve-native-stage.py --host "$@"
    }
    if [ -n "$world_data" ] || [ "${GITHUB_ACTIONS:-}" != true ]; then
      if library=$(resolve_stage); then
        printf 'Staging khaoz_native from %s.\n' "$library"
        set -- "$@" "-p:KhaozNativeLibPath=$library" -p:KhaozNativeLibraryOnly=true
      else
        status=$?
        if [ -n "$world_data" ]; then
          printf 'Missing khaoz_native stage for world-data tests (resolver exit %s):\n%s\nSet KHAOZ_NATIVE_STAGE to a verified stage or install the local native build prerequisites and rerun.\n' "$status" "$world_data" >&2
          exit "$status"
        fi
        printf 'Native physics stage unavailable (exit %s). Building Release tests without it.\n' "$status" >&2
      fi
    fi
  fi
fi
# MSBuild unsets Configuration on references the built solution does not list, so they would build in Debug.
# https://learn.microsoft.com/dotnet/api/microsoft.build.tasks.assignprojectconfiguration.shouldunsetparentconfigurationandplatform
dotnet build "$target" -c Release "$@" -p:ShouldUnsetParentConfigurationAndPlatform=false
normalized_target=$target
case "${OS:-}" in
  Windows_NT) normalized_target=$(printf '%s\n' "$target" | tr '\\' '/') ;;
esac
needs_verifier=false
# Only this checkout's actual canonical files can bypass solution-root inspection.
if [ "$normalized_target" -ef "$PWD/KhaozEngine.slnx" ]; then
  # The architecture guard keeps tooling outside this solution. Retain its shell-only setup path.
  needs_verifier=false
elif [ "$normalized_target" -ef "$PWD/tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj" ]; then
  needs_verifier=true
else
  case "$normalized_target" in
    *.slnx)
      # GPU shards use reduced solutions. Inspect their actual roots rather than widening every shard.
      needs_verifier=$(python3 - "$normalized_target" "$PWD" <<'PY'
import pathlib, sys, xml.etree.ElementTree as ET
solution = pathlib.Path(sys.argv[1]).resolve()
tooling_tests = (pathlib.Path(sys.argv[2]) / 'tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj').resolve()
projects = ET.parse(solution).iter('Project')
print(str(any((solution.parent / project.attrib['Path'].replace('\\', '/')).resolve() == tooling_tests
              for project in projects)).lower())
PY
      )
      ;;
  esac
fi
if [ "$needs_verifier" = true ]; then
  dotnet build tools/Renderer.Perf.Verify/Renderer.Perf.Verify.csproj -c Release
fi
