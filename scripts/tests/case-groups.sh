# Sourced by script tests. Runs groups of cases that share no state, up to GROUP_LIMIT at once, and prints their output
# in the order the groups started. The caller sets TMPROOT, pass and fail. A group reads group_id and OUTFILE.
GROUP_LIMIT=4
group_id=0
group_next=1
group_pids=''

# group <function> [argument]...
group() {
  while [ $((group_id - group_next + 1)) -ge "$GROUP_LIMIT" ]; do group_reap; done
  group_id=$((group_id + 1))
  (
    OUTFILE="$TMPROOT/out.$group_id"
    pass=0
    fail=0
    "$@"
    echo "$pass $fail" > "$TMPROOT/tally.$group_id"
  ) > "$TMPROOT/log.$group_id" 2>&1 &
  group_pids="$group_pids $!"
}

group_reap() {
  set -- $group_pids
  group_pid=$1
  shift
  group_pids="$*"
  group_status=0
  wait "$group_pid" || group_status=$?
  cat "$TMPROOT/log.$group_next"
  if [ "$group_status" = 0 ] && [ -f "$TMPROOT/tally.$group_next" ]; then
    read -r group_pass group_fail < "$TMPROOT/tally.$group_next"
    pass=$((pass + group_pass))
    fail=$((fail + group_fail))
  else
    fail=$((fail + 1))
    echo "  FAIL  a group of cases stopped with status $group_status"
  fi
  group_next=$((group_next + 1))
}

groups_wait() { while [ "$group_next" -le "$group_id" ]; do group_reap; done; }
