# Sourced by the guard tests. Each tool a guard runs gets a stand-in that counts its calls and can fail one of them, so a
# test can fail every step of a guard in turn. The caller sets here, TMPROOT, pass and fail, and defines ok <name> and
# bad <name> <file>.
. "$here/case-groups.sh"
SHIMS="$TMPROOT/shims"
SHIMMED='awk cat cp git grep head mktemp mv sed sh sort tr uniq wc xargs'
shim_case=0
mkdir -p "$SHIMS/real" "$SHIMS/calls"
cat > "$SHIMS/shim" <<'EOF'
#!/bin/sh
tool=${0##*/}
counter="$SHIMS/calls/$tool.$SHIM_CASE"
calls=0
if [ -f "$counter" ]; then read -r calls < "$counter"; fi
calls=$((calls + 1))
echo "$calls" > "$counter"
if [ "$tool $calls" = "${FAIL_CALL:-}" ]; then exit 3; fi
if [ "$tool $calls" != "${STAGE_AFTER_CALL:-}" ]; then exec "$SHIMS/real/$tool" "$@"; fi
"$SHIMS/real/$tool" "$@"
status=$?
"$SHIMS/real/git" add -A
exit "$status"
EOF
chmod +x "$SHIMS/shim"
for tool in $SHIMMED; do
  mkdir "$SHIMS/only-$tool"
  ln -s "$(command -v "$tool")" "$SHIMS/real/$tool"
  ln -s shim "$SHIMS/$tool"
  ln -s ../shim "$SHIMS/only-$tool/$tool"
done
SHIM_OUT="$TMPROOT/shim.out"

# shimmed <FAIL_CALL or STAGE_AFTER_CALL> <tool and call> <shell> <argument>...: the exit code is left in rc.
shimmed() {
  shim_case=$((shim_case + 1))
  shim_run "$@"
}
shim_run() {
  shim_id="$group_id.$shim_case"
  set +e
  (
    export "$1=$2" SHIMS SHIM_CASE="$shim_id"
    case "$2" in
      none) shim_path=$SHIMS ;;
      *) shim_path="$SHIMS/only-${2%% *}" ;;
    esac
    case "$3" in
      sh) shell="$SHIMS/real/sh" ;;
      *) shell=$(command -v "$3") ;;
    esac
    shift 3
    export PATH="$shim_path:$PATH"
    exec "$shell" "$@"
  ) > "$SHIM_OUT" 2>&1 < /dev/null
  rc=$?
  set -e
}

# fails_with_every_tool <name> <shell> <argument>...: the command passes, and fails when any one call it makes fails.
fails_with_every_tool() {
  name=$1
  shift
  shimmed FAIL_CALL none "$@"
  if [ "$rc" = 0 ]; then ok "${name}_passes_when_every_tool_works"
  else bad "${name}_passes_when_every_tool_works (exit $rc)" "$SHIM_OUT"; return 0; fi
  steps=
  for tool in $SHIMMED; do
    [ -f "$SHIMS/calls/$tool.$shim_id" ] || continue
    read -r calls < "$SHIMS/calls/$tool.$shim_id"
    while [ "$calls" -gt 0 ]; do steps="$steps$tool $calls|"; calls=$((calls - 1)); done
  done
  while [ -n "$steps" ]; do
    step=${steps%%|*}
    steps=${steps#*|}
    shim_case=$((shim_case + 1))
    group replay "$name" "$step" "$@"
  done
  groups_wait
}

# replay <name> <tool and call> <shell> <argument>...: one run that must fail, safe beside other replays.
replay() {
  replay_name=$1
  replay_step=$2
  shift 2
  SHIM_OUT="$TMPROOT/shim.$shim_case"
  shim_run FAIL_CALL "$replay_step" "$@"
  if [ "$rc" != 0 ]; then ok "${replay_name}_fails_with_call_$replay_step"
  else bad "${replay_name}_fails_with_call_$replay_step (exit 0)" "$SHIM_OUT"; fi
}
