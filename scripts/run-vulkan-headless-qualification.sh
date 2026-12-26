#!/usr/bin/env bash
set -euo pipefail

scope=${1:?Pass a Vulkan shard, sync or reference}
leg=vulkan-native
if [[ "$scope" != reference ]]; then leg=${VULKAN_SUITE_LEG:?Name the shard plan of this route}; fi
python=${VULKAN_SUITE_PYTHON:-python3}
render=KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj
probe=KhaozEngine.Gpu.Vulkan.Tests/KhaozEngine.Gpu.Vulkan.Tests.csproj
results=TestResults
workspace=$PWD
profile="$results/profile.json"
reference=${VULKAN_GOLDEN_REFERENCE:?A hosted Vulkan run requires a managed reference directory}
if [[ "${RUNNER_OS:-}" == Windows ]]; then
    workspace=$(cygpath -am "$workspace")
fi
export KE_GPU_TESTS=1 KE_RENDERER=managed KE_GRAPHICS_BACKEND=vulkan-native KE_VULKAN_DEVICE=llvmpipe KE_VULKAN_REQUIRED=1
export KE_VULKAN_VALIDATION=strict
unset KE_UPDATE_GOLDENS KE_VULKAN_GOLDEN_REFERENCE KE_VULKAN_GOLDEN_RECORD

build() {
    mkdir -p local-feed
    dotnet restore "$1"
    sh scripts/gpu-shard-build.sh "$1"
}

run_suite() {
    local provider=$1 suite_scope=$2 selection=$3 target=$4 output=$5 status=0
    export KE_VULKAN_TEST_PROVIDER=$provider
    export KE_VULKAN_SUITE_EVIDENCE="$workspace/$output/observations"
    export KE_GOLDEN_EVIDENCE_DIR="$workspace/$output/golden-evidence"
    mkdir -p "$KE_VULKAN_SUITE_EVIDENCE" || return
    selection=$("$python" -B scripts/gpu-test-shards.py comparison-filter "$selection") || return
    selection="$selection&VulkanFixture!=Window"
    local blame=(--blame)
    if [[ "$suite_scope" == diagnostic ]]; then
        blame=(--blame-crash --blame-crash-dump-type full)
    else
        sh scripts/vulkan-suite-discover.sh "$output/discovery.jsonl" "$selection" "$target" || return
    fi
    dotnet test "$target" -c Release --no-build -m:1 -p:TestTfmsInParallel=false --filter "$selection" \
        "${blame[@]}" --logger trx --logger 'console;verbosity=detailed' --results-directory "$output" \
        -- RunConfiguration.MaxCpuCount=1 xUnit.ParallelizeTestCollections=false \
        2>&1 | tee "$output/suite.log" || {
        local exits=("${PIPESTATUS[@]}")
        if ((exits[1])); then return "${exits[1]}"; fi
        status=${exits[0]}
    }
    if [[ "$suite_scope" == diagnostic ]]; then return "$status"; fi
    local options=()
    if [[ "$provider" == candidate ]]; then options+=(--library "$VULKAN_SUITE_NATIVE"); fi
    if [[ "$suite_scope" != probe && "$suite_scope" != contracts ]]; then
        options+=(--differential-test-exit "$status")
        status=0
    fi
    "$python" -B scripts/vulkan-suite-evidence.py check "$provider" "$KE_VULKAN_SUITE_EVIDENCE" "$output" \
        "$output/suite.json" --validation "$KE_VULKAN_VALIDATION" --leg "$leg" --scope "$suite_scope" \
        --profile "$profile" --discovery "$output/discovery.jsonl" "${options[@]}" || status=$?
    return "$status"
}

if [[ "$scope" == reference ]]; then
    mkdir -p "$reference/grids"
    build "$render"
    export KE_VULKAN_GOLDEN_REFERENCE="$reference/grids" KE_VULKAN_GOLDEN_RECORD=1
    filter=$("$python" -B scripts/vulkan-headless-evidence.py golden-filter)
    run_suite control focused "$filter" "$render" "$results/reference-control"
    git diff --exit-code HEAD -- KhaozEngine.Render.Tests/Gpu/goldens
    "$python" -B scripts/vulkan-headless-evidence.py freeze "$reference" "$results/reference-control/suite.json"
    exit
fi

if [[ -n "${VULKAN_SUITE_DIAGNOSTIC:-}" ]]; then
    [[ "$scope" == render-* ]] || exit 2
    mkdir -p "$reference/grids"
    build "$render"
    export KE_VULKAN_GOLDEN_REFERENCE="$reference/grids" KE_VULKAN_GOLDEN_RECORD=1
    filter="(Category!=LiveSocket&Category!=Diagnostic)&($("$python" -B scripts/gpu-test-shards.py filter "$leg" "$scope"))"
    if [[ -n "${VULKAN_SUITE_DIAGNOSTIC_FILTER:-}" ]]; then filter="($filter)&($VULKAN_SUITE_DIAGNOSTIC_FILTER)"; fi
    run_suite control diagnostic "$filter" "$render" "$results/control"
    exit
fi

manifest_digest=${VULKAN_GOLDEN_REFERENCE_MANIFEST_SHA256:?A frozen reference requires its producer manifest digest}
suite_digest=${VULKAN_GOLDEN_REFERENCE_SUITE_SHA256:?A frozen reference requires its managed bake receipt digest}
"$python" -B scripts/vulkan-headless-evidence.py verify-reference "$reference" "$profile" "$manifest_digest" "$suite_digest"
export KE_VULKAN_GOLDEN_REFERENCE="$reference/grids"

filter='Category!=LiveSocket&Category!=Diagnostic'
target=$render
build_target=$render
case "$scope" in
    sync)
        target=KhaozEngine.slnx
        build_target=$target
        export KE_VULKAN_VALIDATION=sync
        filter='(FullyQualifiedName~Golden|FullyQualifiedName~Compute|FullyQualifiedName~FoliageGpuTests)&Category!=Diagnostic'
        ;;
    rest|projects-*)
        target="$results/project-shard.slnx"
        build_target="$results/build-shard.slnx"
        "$python" -B scripts/gpu-test-shards.py solution "$leg" "$scope" KhaozEngine.slnx "$target"
        "$python" -B scripts/gpu-test-shards.py build-solution "$leg" "$scope" KhaozEngine.slnx "$build_target"
        ;;
    render-*)
        slice=$("$python" -B scripts/gpu-test-shards.py filter "$leg" "$scope")
        filter="($filter)&($slice)"
        ;;
    *) exit 2 ;;
esac
if [[ "$scope" == rest ]]; then
    "$python" -B - "$build_target" "$probe" <<'PY'
import sys
import xml.etree.ElementTree as ET

target, probe = sys.argv[1:]
solution = ET.parse(target)
ET.SubElement(solution.getroot(), "Project", Path="../" + probe)
solution.write(target, encoding="unicode")
PY
fi

build "$build_target"
"$python" -B scripts/vulkan-suite-evidence.py stage "$VULKAN_SUITE_NATIVE" \
    --qualification "$VULKAN_STAGE_QUALIFICATION"

if [[ "$scope" == render-* ]]; then
    dotnet test "$render" -c Release --no-build --list-tests > "$results/render-list.log"
    "$python" -B scripts/gpu-test-shards.py check-render "$leg" "$results/render-list.log"
fi

status=0
for provider in control candidate; do
    output="$results/$provider"
    outcome=success
    if ! run_suite "$provider" "$scope" "$filter" "$target" "$output"; then
        status=1
        outcome=failure
    fi
    if [[ "$scope" != sync ]]; then
        "$python" -B scripts/gpu-test-shards.py report "$leg" "$scope" "$outcome" "$output" "$output/shard.json"
    fi
    if [[ "$scope" == rest ]]; then
        probe_filter='FullyQualifiedName~VulkanSuiteSelectionTests|FullyQualifiedName~PublishedTestKitIgnoresTheCandidateSelector'
        run_suite "$provider" probe "$probe_filter" "$probe" "$results/probe-$provider" || status=1
    fi
done
if [[ "$scope" == rest ]]; then
    export KE_NATIVE_TESTS=1
    contracts='Category=Native&FullyQualifiedName!~CandidateNativeAssetRefusals&FullyQualifiedName!~PinnedStartupReportsLibraryAndDriverRefusals'
    run_suite candidate contracts "$contracts" "$probe" "$results/contracts" || status=1
fi
"$python" -B scripts/vulkan-headless-evidence.py pair "$results" "$scope" --reference "$reference" "$manifest_digest" "$suite_digest" || status=1
exit "$status"
