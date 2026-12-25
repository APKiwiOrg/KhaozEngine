# Sourced by the guard tests. Each tool a guard runs gets a stand-in that counts its calls and can fail one of them, so a
# test can fail every step of a guard in turn. The caller sets TMPROOT and defines ok <name> and bad <name> <file>.
SHIMS="$TMPROOT/shims"
SHIMMED='awk cat cp git grep head mktemp mv sed sh sort tr uniq wc xargs'
mkdir -p "$SHIMS/real" "$SHIMS/calls"
cat > "$SHIMS/shim" <<'EOF'
#!/bin/sh
tool=${0##*/}
shims=${0%/*}
calls=0
if [ -f "$shims/calls/$tool" ]; then read -r calls < "$shims/calls/$tool"; fi
calls=$((calls + 1))
echo "$calls" > "$shims/calls/$tool"
if [ "$tool $calls" = "${FAIL_CALL:-}" ]; then exit 3; fi
if [ "$tool $calls" != "${STAGE_AFTER_CALL:-}" ]; then exec "$shims/real/$tool" "$@"; fi
"$shims/real/$tool" "$@"
status=$?
"$shims/real/git" add -A
exit "$status"
EOF
chmod +x "$SHIMS/shim"
for tool in $SHIMMED; do
  ln -s "$(command -v "$tool")" "$SHIMS/real/$tool"
  ln -s shim "$SHIMS/$tool"
done
SHIM_OUT="$TMPROOT/shim.out"

# shimmed <FAIL_CALL or STAGE_AFTER_CALL> <tool and call> <shell> <argument>...: the exit code is left in rc.
shimmed() {
  rm -f "$SHIMS"/calls/*
  set +e
  (
    export "$1=$2"
    shell=$(command -v "$3")
    shift 3
    export PATH="$SHIMS:$PATH"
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
    [ -f "$SHIMS/calls/$tool" ] || continue
    read -r calls < "$SHIMS/calls/$tool"
    while [ "$calls" -gt 0 ]; do steps="$steps$tool $calls|"; calls=$((calls - 1)); done
  done
  while [ -n "$steps" ]; do
    step=${steps%%|*}
    steps=${steps#*|}
    shimmed FAIL_CALL "$step" "$@"
    if [ "$rc" != 0 ]; then ok "${name}_fails_with_call_$step"
    else bad "${name}_fails_with_call_$step (exit 0)" "$SHIM_OUT"; fi
  done
}
