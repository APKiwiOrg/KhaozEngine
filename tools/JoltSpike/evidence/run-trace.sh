#!/usr/bin/env bash
set -euo pipefail

mode=$1
out=$2
if [ "$mode" = trace-repeat ]; then
    python tools/JoltSpike/evidence/receipt_io.py verify-campaign
fi
recipe=tools/JoltSpike/Trace/Fixtures/ordered-world.bin
python tools/JoltSpike/evidence/receipt_io.py verify-feed "$KHAOZ_NATIVE_FEED"
mkdir -p local-feed "$out"
unset KhaozNativeLibPath LD_LIBRARY_PATH LD_PRELOAD DYLD_LIBRARY_PATH DYLD_FALLBACK_LIBRARY_PATH DYLD_INSERT_LIBRARIES

build="$RUNNER_TEMP/trace"
dotnet build tools/JoltSpike/Trace -c Release -o "$build" -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" \
    -p:RestoreConfigFile="$PWD/native/smoke/nuget.config"
trace="$build/JoltSpike.Trace.dll"
case "$RID" in
    linux-*) library=libkhaoz_native.so ;;
    osx-arm64) library=libkhaoz_native.dylib ;;
    win-x64) library=khaoz_native.dll ;;
esac
cp "$trace" "$build/KhaozEngine.Physics.Jolt.dll" "$out/"
cp "$recipe" "$out/recipe"
recipe="$out/recipe"
stamp=(--feed "$KHAOZ_NATIVE_FEED" --rid "$RID" --file "native=$build/runtimes/$RID/native/$library"
    --file "managed=$out/JoltSpike.Trace.dll" --file "adapter=$out/KhaozEngine.Physics.Jolt.dll" --file "recipe=$out/recipe")
python tools/JoltSpike/evidence/receipt_io.py stamp "$mode" "$out/identity.json" "${stamp[@]}"

run_trace() {
    local name=$1 workers=$2
    shift 2
    dotnet "$trace" run --fixture "$recipe" --workers "$workers" --output "$out/$name.json" "$@"
    stamp+=(--file "$name.json=$out/$name.json")
}

if [ "$mode" = trace-repeat ]; then
    run_trace single-1 single
    run_trace single-2 single
    run_trace single-restore single --restore-tick 32
    run_trace bounded-1 bounded
    run_trace bounded-2 bounded
    run_trace bounded-restore bounded --restore-tick 32
    failed=0
    for trial in single-2 single-restore bounded-1 bounded-2 bounded-restore; do
        dotnet "$trace" compare "$out/single-1.json" "$out/$trial.json" > "$out/$trial.compare.log" 2>&1 || failed=1
    done
else
    run_trace single-1 single --restore-tick 32
fi
python tools/JoltSpike/evidence/receipt_io.py stamp "$mode" "$out/identity.json" "${stamp[@]}"
exit "${failed:-0}"
