#!/bin/bash
# usage: run.sh FOLDER    runs the list on this hosted Mac, first with main's native library (before), then with the branch's (after)
set -u
root=$1; mkdir -p "$root/logs"; bad=0
sw_vers | tr '\n' ' '; echo
while IFS='|' read -r part host what more; do
  [ -n "$part" ] || continue
  log=$root/logs/$part-$host-$what${more:+-${more// /-}}.log
  (cd "$root/$part" && KE_GRAPHICS_BACKEND=metal-native KE_WINDOW_PROVIDER=$host perl -e 'alarm shift; exec @ARGV or die $!' 95 dotnet MetalWindowSmoke.dll quit box "what=$what" $more) > "$log" 2>&1 < /dev/null
  code=$?
  echo "RESULT $part host=$host what=$what $more code=$code $(grep -hE '^CLOSE' "$log")"
  grep -hE '^(CHECK|PLACE|BAD|RUN threw|STALLED|Unhandled)' "$log" | sed 's/^/RESULT   /' | cut -c1-700
  [ "$part" = before ] || [ $code = 0 ] || bad=$((bad + 1))
done <<'LIST'
before|native|button|stuck
before|silk|button|stuck
after|native|button|stuck
after|silk|button|stuck
after|native|broken|stuck
after|silk|broken|stuck
before|native|settled|
after|native|settled|
LIST
echo "RESULT runs with a finding after the repair: $bad"
[ $bad = 0 ]
