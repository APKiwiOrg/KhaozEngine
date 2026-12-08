#!/usr/bin/env bash
set -euo pipefail
destination=${1:?retained stage directory is required}
plan=$(cat)
if [[ $(jq -r '.native or (.candidate != true and (((.native_test_rids + .pr_physics_rids) | length) == 0))' <<< "$plan") == true ]]; then
  printf '%s\n' "$plan"
  exit 0
fi

resolve() {
  if [[ -n ${KE_NATIVE_STAGE_RESOLVER:-} ]]; then
    "$KE_NATIVE_STAGE_RESOLVER" "$@"
  else
    python3 -B scripts/resolve-native-stage.py "$@"
  fi
}

rids=$(jq -r '(.native_test_rids + .pr_physics_rids + (if .candidate then ["linux-x64", "osx-arm64"] else [] end)) | unique[]' <<< "$plan")
mkdir -p "$destination"
while IFS= read -r rid; do
  args=(--host --rid "$rid")
  if [[ "$rid" == linux-x64 ]] && jq -e '(.world_data_tests | length) > 0' <<< "$plan" > /dev/null; then
    args+=(--world-data)
  fi
  if jq -e --arg rid "$rid" '(.pr_physics_rids // []) | index($rid) != null' <<< "$plan" > /dev/null; then
    mkdir -p "$destination/qualification"
    args+=(--physics-qualification "$destination/qualification/$rid.json")
  fi
  if library=$(resolve "${args[@]}"); then
    cp -R "$library/../.." "$destination/$rid"
  else
    status=$?
    if [[ $status != 22 ]]; then
      exit "$status"
    fi
    jq '.native = true' <<< "$plan"
    exit 0
  fi
done <<< "$rids"
printf '%s\n' "$plan"
