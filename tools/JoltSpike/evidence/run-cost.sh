#!/usr/bin/env bash
set -euo pipefail

out=$1
pass=$2
case "$pass" in scoring|attribution) ;; *) exit 2 ;; esac
python tools/JoltSpike/evidence/receipt_io.py verify-campaign
mkdir -p local-feed "$out"
unset KhaozNativeLibPath LD_LIBRARY_PATH LD_PRELOAD DYLD_LIBRARY_PATH DYLD_FALLBACK_LIBRARY_PATH DYLD_INSERT_LIBRARIES

case "$RID" in
    osx-arm64) preset=macos-arm64; library=libkhaoz_native.dylib ;;
    linux-x64)
        preset=linux-x64
        library=libkhaoz_native.so
        if [ "$pass" = scoring ]; then
            printf 'FROM %s\nRUN command -v ninja >/dev/null || pipx install ninja==1.13.2\n' "$M3_MANYLINUX_X64" \
                | docker build -t m3-jolt-cost-build -
        fi
        ;;
esac
case "$WORKLOAD" in
    physics) recipe=tools/JoltSpike/Cost/Fixtures/physics-ticks.json ;;
    cloth)
        recipe=tools/JoltSpike/Cost/Fixtures/wearer-32.json
        if [ "$pass" = scoring ]; then
            git fetch --no-tags origin refs/heads/feature/equipment-fit-simulated-cloth-design
        fi
        ;;
esac

cp "$recipe" "$out/recipe"
recipe="$out/recipe"
stamp=(--rid "$RID" --file "recipe=$out/recipe")
configure_and_build() {
    local build_dir=$1 probes=$2
    local configure=(cmake --preset "$preset" -S native -B "$build_dir" -DFETCHCONTENT_FULLY_DISCONNECTED=ON
        "-DKHAOZ_COST_SOURCE_SHA=$SPIKE_HEAD" "-DKHAOZ_COST_PROBES=$probes"
        "-DKHAOZ_JOLT_CROSS_PLATFORM_DETERMINISTIC=$VARIANT")
    if [ "$RID" = linux-x64 ]; then
        docker run --rm --network none -v "$PWD:$PWD:ro" -v "$RUNNER_TEMP:$RUNNER_TEMP" -w "$PWD" \
            -e GIT_CONFIG_COUNT=1 -e GIT_CONFIG_KEY_0=safe.directory -e "GIT_CONFIG_VALUE_0=$PWD" \
            m3-jolt-cost-build bash -euo pipefail -c '
                export PATH="$PATH:/root/.local/bin"
                build_dir=$1
                shift
                "$@"
                cmake --build "$build_dir" --target khaoz_native
            ' _ "$build_dir" "${configure[@]}"
    else
        "${configure[@]}"
        cmake --build "$build_dir" --target khaoz_native
    fi
}
build_pass() {
    local pass=$1 probes=on managed_probes=true fallback_mode=--fallback-host
    local fallback="$RUNNER_TEMP/fallback-$pass"
    if [ "$pass" = scoring ]; then
        probes=off
        managed_probes=false
        fallback_mode=--fallback-host-scoring
    fi
    if [ "$WORKLOAD" = cloth ]; then
        sh tools/JoltSpike/cloth/export-reference.sh "$PWD" "$fallback" "$fallback_mode"
        cp "$fallback/KhaozEngine.Render.Tests.dll" "$out/$pass-fallback-host.dll"
        stamp+=(--file "$pass-fallback-host.dll=$out/$pass-fallback-host.dll")
    fi
    local native_build="$RUNNER_TEMP/native-$pass"
    local stage="$RUNNER_TEMP/stage-$pass"
    local managed="$RUNNER_TEMP/managed-$pass"
    local binary="$stage/lib/$RID/$library"
    local audit="$out/$pass-audit.json"
    local database="$native_build/compile_commands.json"
    configure_and_build "$native_build" "$probes"
    sh native/scripts/stage-library.sh "$native_build" "$RID" "$stage"
    python native/scripts/check-physics-abi.py --binary "$RID" "$binary"
    python native/scripts/check-physics-build-flags.py "$RID" "$database" \
        --determinism "$VARIANT" --probes "$probes" --artifact "$binary" --receipt "$audit"
    python native/scripts/check-runtime-floor.py "$RID" "$binary" "$database" > "$out/$pass-runtime.txt"
    dotnet build tools/JoltSpike/Cost -c Release -o "$managed" -p:KhaozCostProbes="$managed_probes" \
        -p:KhaozNativeLibPath="$stage/lib/$RID" -t:Rebuild
    if [ "$WORKLOAD" = cloth ] && [ "$pass" = scoring ]; then
        python tools/JoltSpike/evidence/check-cloth-scoring.py "$managed" "$fallback"
    fi
    local app="$managed/JoltSpike.Cost.dll"
    local asset="$managed/runtimes/$RID/native/$library"
    cmp "$binary" "$asset"
    cp "$database" "$out/$pass-compile_commands.json"
    cp "$app" "$out/$pass-managed.dll"
    cp "$managed/KhaozEngine.Physics.Jolt.dll" "$out/$pass-adapter.dll"
    cp "$managed/KhaozEngine.Physics.Bepu.dll" "$out/$pass-bepu.dll"
    cp "$asset" "$out/$pass-$library"
    stamp+=(--file "$pass-audit.json=$audit" --file "$pass-runtime.txt=$out/$pass-runtime.txt"
        --file "$pass-compile_commands.json=$out/$pass-compile_commands.json"
        --file "$pass-managed.dll=$out/$pass-managed.dll"
        --file "$pass-adapter.dll=$out/$pass-adapter.dll"
        --file "$pass-bepu.dll=$out/$pass-bepu.dll"
        --file "$pass-$library=$out/$pass-$library")
}

measure() {
    local pass=$1 receipt="$out/$1.json"
    local audit="$out/$pass-audit.json"
    local hash=(python -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1], "rb").read()).hexdigest())')
    KE_JOLT_FALLBACK_HOST="$RUNNER_TEMP/fallback-$pass" \
        dotnet "$RUNNER_TEMP/managed-$pass/JoltSpike.Cost.dll" --mode measure --workload "$WORKLOAD" \
        --fixture "$recipe" --pass "$pass" --approved-sha "$SPIKE_HEAD" --host "$RID" \
        --determinism "$VARIANT" --samples "$SAMPLES" --build-audit "$audit" \
        --audit-sha256 "$("${hash[@]}" "$audit")" --native-sha256 "$("${hash[@]}" "$out/$pass-$library")" \
        --output "$receipt"
    stamp+=(--file "$pass.json=$receipt")
}

write_identity() {
    python tools/JoltSpike/evidence/receipt_io.py stamp "cost-$WORKLOAD" "$out/identity.json" "${stamp[@]}"
}

build_pass "$pass"
if [ "$pass" = attribution ]; then
    write_identity
fi
measure "$pass"
if [ "$WORKLOAD" = physics ] && [ "$pass" = attribution ]; then
    dotnet "$RUNNER_TEMP/managed-attribution/JoltSpike.Cost.dll" --mode combine --fixture "$recipe" \
        --scoring "$3" --attribution "$out/attribution.json" --output "$out/combined.json"
    stamp+=(--file "combined.json=$out/combined.json")
fi
write_identity
