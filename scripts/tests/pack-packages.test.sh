#!/bin/sh
set -eu
root=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
fixture=$(mktemp -d "${TMPDIR:-/tmp}/pack-packages.XXXXXX")
trap 'rm -rf "$fixture"' EXIT
repo="$fixture/repo"
mkdir -p "$fixture/bin" "$repo/scripts"
cp "$root/scripts/pack-packages.sh" "$root/scripts/check-shader-package-graph.py" "$repo/scripts/"
python3 -B "$root/scripts/tests/pack-stage-fixture.py" copy "$repo"
git -C "$repo" init -q --template=
git -C "$repo" add -f scripts native
git -C "$repo" -c user.name=Fixture -c user.email=fixture@example.invalid -c commit.gpgsign=false \
  commit -q --no-verify -m fixture
export PACK_COMMANDS="$fixture/commands"
export PACK_STAGES="$fixture/stages"
export PACK_OUTPUT="$fixture/artifact output"
cat > "$fixture/bin/dotnet" <<'STUB'
#!/bin/sh
printf '%s\n' "$*" >> "$PACK_COMMANDS"
printf '%s\n' "$KHAOZ_NATIVE_STAGE" >> "$PACK_STAGES"
[ "${PACK_FAIL:-0}" = 0 ] || exit "$PACK_FAIL"
mkdir -p "$PACK_OUTPUT"
cp "$PACK_ARTIFACT" "$PACK_OUTPUT/Fixture.1.0.0.nupkg"
STUB
chmod +x "$fixture/bin/dotnet"
export PATH="$fixture/bin:$PATH"

failures=0
pack() {
  : > "$PACK_COMMANDS"
  : > "$PACK_STAGES"
  code=0
  stage_arg=$1
  shift
  PACK_ARTIFACT=${PACK_ARTIFACT:-"$fixture/runtime.nupkg"} KHAOZ_NATIVE_STAGE=$stage_arg \
    sh "$repo/scripts/pack-packages.sh" -c Release -o "$PACK_OUTPUT" --no-build "$@" || code=$?
}

archive() {
  python3 -B - "$@" <<'PY'
import sys
from zipfile import ZipFile

with ZipFile(sys.argv[1], "w") as package:
    package.writestr("Fixture.nuspec", "<package><metadata><id>Fixture</id><version>1.0.0</version></metadata></package>")
    for artifact in sys.argv[2:]:
        package.writestr(artifact, b"fixture payload")
PY
}

archive "$fixture/runtime.nupkg" lib/net10.0/Vortice.D3DCompiler.dll runtimes/linux-x64/native/libkhaoz_native.so
stage="$fixture/verified stage"
faults='missing-rid wrong-rid wrong-digest stale-inputs wrong-image wrong-compiler wrong-cmake wrong-ninja'
python3 -B "$root/scripts/tests/pack-stage-fixture.py" stage-set "$repo" "$stage" $faults
stage=$(cd "$stage" && pwd -P)
# Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2042
pack '../verified stage'
expected_domains=$(awk '$2 != "core" { print $2 }' "$root/native/areas.txt" | LC_ALL=C sort -u | paste -sd ';' -)
expected_domains=$(printf '%s' "$expected_domains" | sed 's/;/%3B/g')
cat > "$fixture/expected" <<EOF
pack KhaozEngine.slnx -c Release -o $PACK_OUTPUT --no-build -p:ShouldUnsetParentConfigurationAndPlatform=false
pack tools/Coverage.Verify/Coverage.Verify.csproj -c Release -o $PACK_OUTPUT --no-build
pack native/KhaozEngine.Native.csproj -c Release -o $PACK_OUTPUT --no-build -p:KhaozNativeStage=$stage -p:KhaozNativeDomains=$expected_domains
EOF
if [ "$code" != 0 ] || ! cmp "$fixture/expected" "$PACK_COMMANDS"; then
  echo "FAIL: complete stage, expected the full pack inventory (exit $code)"
  failures=$((failures + 1))
fi
printf '%s\n' "$stage" "$stage" "$stage" > "$fixture/expected-stages"
if ! cmp "$fixture/expected-stages" "$PACK_STAGES"; then
  echo 'FAIL: each pack must receive the verified absolute native stage'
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

for fault in absent $faults; do
  stage_arg="$fixture/$fault"
  expected=21
  if [ "$fault" = absent ]; then
    stage_arg=''
    expected=20
  fi
  pack "$stage_arg"
  if [ "$code" != "$expected" ] || [ -s "$PACK_COMMANDS" ]; then
    echo "FAIL: $fault, expected exit $expected and no pack (exit $code)"
    cat "$PACK_COMMANDS"
    failures=$((failures + 1))
  fi
done

for artifact in lib/net10.0/KhaozEngine.ShaderBuild.dll lib/net10.0/Silk.NET.SPIRV.Cross.dll \
    runtimes/win-x64/native/shaderc_shared.dll runtimes/linux-x64/native/libspirv-cross.so.1 \
    tools/osx-arm64/native/libslang-compiler.dylib; do
  archive "$fixture/compiler.nupkg" "$artifact"
  PACK_ARTIFACT="$fixture/compiler.nupkg" pack "$stage"
  if [ "$code" != 1 ]; then
    echo "FAIL: compiler payload $artifact, expected exit 1, got $code"
    failures=$((failures + 1))
  fi
done

PACK_FAIL=17 pack "$stage"
[ "$code" = 17 ]
[ "$(wc -l < "$PACK_COMMANDS" | tr -d ' ')" = 1 ]
[ "$failures" = 0 ]
printf '%s\n' 'pack-packages: argument forwarding, stage validation, compiler payload refusal and failure propagation passed'
