#!/bin/sh
set -eu
root=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
fixture=$(mktemp -d "${TMPDIR:-/tmp}/pack-packages.XXXXXX")
trap 'rm -rf "$fixture"' EXIT
mkdir -p "$fixture/bin"
export PACK_COMMANDS="$fixture/commands"
cat > "$fixture/bin/dotnet" <<'STUB'
#!/bin/sh
printf '%s\n' "$*" >> "$PACK_COMMANDS"
exit "${PACK_FAIL:-0}"
STUB
chmod +x "$fixture/bin/dotnet"
export PATH="$fixture/bin:$PATH"

failures=0
pack() {
  : > "$PACK_COMMANDS"
  code=0
  stage_arg=$1
  shift
  KHAOZ_NATIVE_STAGE=$stage_arg sh "$root/scripts/pack-packages.sh" -c Release -o artifact-output --no-build "$@" || code=$?
}

stage="$fixture/verified stage"
python3 -B "$root/scripts/tests/pack-stage-fixture.py" stage "$root" "$stage"
stage=$(cd "$stage" && pwd -P)
pack "$stage"
expected_domains=$(awk '$2 != "core" { print $2 }' "$root/native/areas.txt" | LC_ALL=C sort -u | paste -sd ';' -)
expected_domains=$(printf '%s' "$expected_domains" | sed 's/;/%3B/g')
cat > "$fixture/expected" <<EOF
pack KhaozEngine.slnx -c Release -o artifact-output --no-build
pack tools/Coverage.Verify/Coverage.Verify.csproj -c Release -o artifact-output --no-build
pack native/KhaozEngine.Native.csproj -c Release -o artifact-output --no-build -p:KhaozNativeStage=$stage -p:KhaozNativeDomains=$expected_domains
EOF
if [ "$code" != 0 ] || ! cmp "$fixture/expected" "$PACK_COMMANDS"; then
  echo "FAIL: complete stage, expected the full pack inventory (exit $code)"
  failures=$((failures + 1))
fi

override=-p:KhaozNativeDomains=fixture-invalid
pack "$stage" "$override"
sed "s/--no-build/--no-build $override/" "$fixture/expected" > "$fixture/expected-override"
if [ "$code" != 0 ] || ! cmp "$fixture/expected-override" "$PACK_COMMANDS"; then
  echo "FAIL: conflicting domain argument, expected the shipping domains to take precedence (exit $code)"
  cat "$PACK_COMMANDS"
  failures=$((failures + 1))
fi

for fault in absent missing-rid wrong-rid wrong-digest stale-inputs wrong-image wrong-compiler wrong-cmake wrong-ninja; do
  stage_arg="$fixture/$fault"
  expected=21
  if [ "$fault" = absent ]; then
    stage_arg=''
    expected=20
  else
    python3 -B "$root/scripts/tests/pack-stage-fixture.py" stage "$root" "$stage_arg" "$fault"
  fi
  pack "$stage_arg"
  if [ "$code" != "$expected" ] || [ -s "$PACK_COMMANDS" ]; then
    echo "FAIL: $fault, expected exit $expected and no pack (exit $code)"
    cat "$PACK_COMMANDS"
    failures=$((failures + 1))
  fi
done

PACK_FAIL=17 pack "$stage"
[ "$code" = 17 ]
[ "$(wc -l < "$PACK_COMMANDS" | tr -d ' ')" = 1 ]
[ "$failures" = 0 ]
printf '%s\n' 'pack-packages: argument forwarding, verified stage, refusal before pack and failure propagation passed'
