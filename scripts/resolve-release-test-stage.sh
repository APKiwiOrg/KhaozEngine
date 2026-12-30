#!/bin/sh
set -eu
target=${1:?A Release build target is required}
shift
if [ -n "${KhaozNativeLibPath:-}" ] || [ ! -d native ]; then exit 0; fi
stage_later=${KhaozNativeStageLater:-false}
expect_property=false
for argument do
  case "$argument" in
    --) break ;;
    --[pP][rR][oO][pP][eE][rR][tT][yY])
      expect_property=true
      continue
      ;;
    [-/][pP]:*|[-/][pP][rR][oO][pP][eE][rR][tT][yY]:*|--[pP][rR][oO][pP][eE][rR][tT][yY]:*)
      property=${argument#*:}
      ;;
    *)
      if [ "$expect_property" = false ]; then continue; fi
      property=$argument
      ;;
  esac
  expect_property=false
  properties=$(printf '%s' "$property" | tr '[:upper:],' '[:lower:];')
  case ";$properties" in
    *';khaoznativestagelater='*)
      stage_later=${properties##*khaoznativestagelater=}
      stage_later=${stage_later%%;*}
      ;;
  esac
  case ";$properties" in
    *';khaoznativelibpath='*)
      library=";$properties"
      library=${library#*;khaoznativelibpath=}
      if [ -n "${library%%;*}" ]; then exit 0; fi
      printf 'An empty KhaozNativeLibPath stages no khaoz_native. Pass a verified library directory or omit the property.\n' >&2
      exit 2
      ;;
  esac
done

case "$stage_later" in [tT][rR][uU][eE]) exit 0 ;; esac

python=python3
if [ "${OS:-}" = Windows_NT ]; then
  python=python
  target=$(printf '%s\n' "$target" | tr '\\' '/')
fi
world_data=$("$python" -B scripts/world_data_projects.py "$target")
physics=$("$python" -B scripts/world_data_projects.py --physics "$target")
render=$("$python" -B scripts/world_data_projects.py --render "$target")
if [ -z "$world_data$physics$render" ]; then exit 0; fi
set -- --host --allow-reused-objects
if [ "${GITHUB_ACTIONS:-}" != true ]; then set -- "$@" --allow-local-build; fi
if [ -n "$world_data" ]; then
  set -- "$@" --world-data
fi
if [ -n "$render" ]; then set -- "$@" --render; fi
if [ "${GITHUB_ACTIONS:-}" = true ] && [ -n "$world_data$render" ]; then
  set -- "$@" --allow-ci-build
fi
if library=$("$python" -B scripts/resolve-native-stage.py "$@") && [ -n "$library" ]; then
  printf 'Staging khaoz_native from %s.\n' "$library" >&2
  printf '%s\n' "$library"
else
  status=$?
  printf 'Missing khaoz_native stage for Release tests:\n%s\n%s\n%s\nSet KHAOZ_NATIVE_STAGE to a verified stage or install the local native build prerequisites and rerun.\n' "$physics" "$world_data" "$render" >&2
  if [ "$status" -eq 0 ]; then status=1; fi
  exit "$status"
fi
