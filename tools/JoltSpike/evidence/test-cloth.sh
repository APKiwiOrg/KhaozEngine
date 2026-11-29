#!/usr/bin/env bash
set -euo pipefail

out=$1
test "$(git rev-parse HEAD)" = "$SPIKE_HEAD"
python tools/JoltSpike/evidence/receipt_io.py verify-feed "$KHAOZ_NATIVE_FEED"
export KE_JOLT_CLOTH_QUALIFY=1 KE_JOLT_CLOTH_RECEIPT="$out"
mkdir -p local-feed "$out"
trap 'printf "{\"exit\":%s}\n" "$?" > "$out/result.json"' EXIT
asset_dir="$PWD/stage/native/lib/$RID"
native_asset=$(find "$asset_dir" -type f)
cp stage/native/cloth-assets/* "$asset_dir/"
status=0
dotnet test KhaozEngine.Physics.Jolt.Tests -c Release -p:KhaozNativeLibPath="$asset_dir" \
    --filter FullyQualifiedName~DetailedCapeMeetsFrozenGates \
    --logger 'trx;LogFileName=cloth-qualification.trx' --results-directory "$out" \
    2>&1 | tee "$out/cloth-qualification.log" || status=$?
cp KhaozEngine.Physics.Jolt.Tests/bin/Release/net10.0/KhaozEngine.Physics.Jolt.Tests.dll "$out/"
python tools/JoltSpike/evidence/receipt_io.py stamp cloth "$out/identity.json" \
    --rid "$RID" --feed "$KHAOZ_NATIVE_FEED" --file "native=$native_asset" \
    --file "managed=$out/KhaozEngine.Physics.Jolt.Tests.dll" \
    --file recipe=KhaozEngine.Physics.Jolt.Tests/Fixtures/Cloth/reference.json
for underlayer in flat raised; do
    for submission in direct batch; do
        test -s "$out/cloth-$underlayer-$submission.json"
    done
done
if [ "$status" -ne 0 ]; then exit "$status"; fi
python native/scripts/check-required-tests.py "$out/cloth-qualification.trx" --minimum 4 \
    --require 'KhaozEngine.Tests.Physics.Jolt.WearableClothTests.DetailedCapeMeetsFrozenGates*'
