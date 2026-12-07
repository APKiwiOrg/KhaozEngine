#!/bin/sh
set -eu
target=${1:?A Release build target is required}
shift
if [ -n "${KhaozNativeLibPath:-}" ] || [ ! -d native ]; then exit 0; fi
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
  case ";$properties" in *';khaoznativelibpath='*) exit 0 ;; esac
done

python=python3
if [ "${OS:-}" = Windows_NT ]; then
  python=python
  target=$(printf '%s\n' "$target" | tr '\\' '/')
fi
world_data=$("$python" -B scripts/world_data_projects.py "$target") || exit 0
if [ -z "$world_data" ] && [ "${GITHUB_ACTIONS:-}" = true ]; then exit 0; fi
set -- --host
if [ "${GITHUB_ACTIONS:-}" != true ]; then set -- "$@" --allow-local-build; fi
if [ -n "$world_data" ]; then
  set -- "$@" --world-data
  if [ "${GITHUB_ACTIONS:-}" = true ]; then set -- "$@" --allow-ci-build; fi
fi
if library=$("$python" -B scripts/resolve-native-stage.py "$@"); then
  printf 'Staging khaoz_native from %s.\n' "$library" >&2
  printf '%s\n' "$library"
else
  status=$?
  if [ -n "$world_data" ]; then
    printf 'Missing khaoz_native stage for world-data tests (resolver exit %s):\n%s\nSet KHAOZ_NATIVE_STAGE to a verified stage or install the local native build prerequisites and rerun.\n' "$status" "$world_data" >&2
    exit "$status"
  fi
  printf 'Native physics stage unavailable (exit %s). Building Release tests without it.\n' "$status" >&2
fi
