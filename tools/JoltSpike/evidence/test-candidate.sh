#!/usr/bin/env bash
set -euo pipefail

out=$1
evidence=tools/JoltSpike/evidence
python "$evidence/receipt_io.py" verify-feed "$KHAOZ_NATIVE_FEED"
mkdir -p local-feed "$out"
unset KhaozNativeLibPath LD_LIBRARY_PATH LD_PRELOAD DYLD_LIBRARY_PATH DYLD_FALLBACK_LIBRARY_PATH DYLD_INSERT_LIBRARIES

failed=0
run_fixtures() {
    local suite=$1 config project filter
    config=$(python "$evidence/candidate_inventory.py" "$suite")
    project=${config%%$'\n'*}
    filter=${config#*$'\n'}
    if [ "$suite" != installed-shapes ]; then
        filter="($filter)&Category!=Diagnostic&Category!=LiveSocket"
    fi
    dotnet test "$project" -c Release -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" \
        -p:RestoreConfigFile="$PWD/native/smoke/nuget.config" \
        --filter "$filter" --logger "trx;LogFileName=$suite.trx" --results-directory "$out" || failed=1
    python "$evidence/candidate_inventory.py" "$suite" "$out/$suite.trx" || failed=1
    local build="$project/bin/Release/net10.0"
    local stamp=()
    if [ -f "$build/$project.dll" ]; then
        cp "$build/$project.dll" "$out/$suite.dll"
        stamp+=(--file "$suite.dll=$out/$suite.dll")
    fi
    if [ -f "$out/$suite.trx" ]; then
        stamp+=(--file "$suite.trx=$out/$suite.trx")
    fi
    if [ -f "$build/KhaozEngine.Physics.Jolt.dll" ]; then
        cp "$build/KhaozEngine.Physics.Jolt.dll" "$out/$suite-adapter.dll"
        stamp+=(--file "$suite-adapter.dll=$out/$suite-adapter.dll")
    fi
    if [ "$suite" != installed-shapes ] && [ -f "$build/KhaozEngine.Physics.Bepu.dll" ]; then
        cp "$build/KhaozEngine.Physics.Bepu.dll" "$out/$suite-bepu.dll"
        stamp+=(--file "$suite-bepu.dll=$out/$suite-bepu.dll")
    fi
    python "$evidence/receipt_io.py" stamp candidate "$out/$suite-identity.json" \
        --feed "$KHAOZ_NATIVE_FEED" --rid "$RID" --file "native=$build/runtimes/$RID/native/libkhaoz_native.so" \
        "${stamp[@]}" || failed=1
}

run_fixtures game
run_fixtures movement
run_fixtures tile
run_fixtures installed-shapes
exit "$failed"
