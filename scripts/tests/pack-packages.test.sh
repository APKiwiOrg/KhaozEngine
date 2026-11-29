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
  KHAOZ_NATIVE_STAGE=$1 sh "$root/scripts/pack-packages.sh" -c Release -o artifact-output --no-build || code=$?
}

stage="$fixture/verified stage"
python3 -B "$root/scripts/tests/pack-stage-fixture.py" stage "$root" "$stage"
stage=$(cd "$stage" && pwd -P)
pack "$stage"
cat > "$fixture/expected" <<EOF
pack KhaozEngine.slnx -c Release -o artifact-output --no-build
pack tools/Coverage.Verify/Coverage.Verify.csproj -c Release -o artifact-output --no-build
pack native/KhaozEngine.Native.csproj -c Release -o artifact-output --no-build -p:KhaozNativeStage=$stage
EOF
if [ "$code" != 0 ] || ! cmp "$fixture/expected" "$PACK_COMMANDS"; then
  echo "FAIL: complete stage, expected the full pack inventory (exit $code)"
  failures=$((failures + 1))
fi

for fault in absent missing-rid wrong-rid wrong-digest stale-inputs; do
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
