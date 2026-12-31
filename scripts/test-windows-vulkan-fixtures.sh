#!/bin/sh
set -eu

project=$1
results=$2
fixtures=$3
fixtures_windows=$(cygpath -aw "$fixtures")
system_loader=$KE_VULKAN_SUITE_SYSTEM_LOADER
# These cases run on Linux in Product CI, and here with the same settings.
unset KE_GRAPHICS_BACKEND KE_VULKAN_REQUIRED KE_VULKAN_SUITE_EVIDENCE KE_VULKAN_SUITE_LOADER KE_VULKAN_TEST_PROVIDER
export KE_VULKAN_VALIDATION=1
export KE_GPU_FIXTURE_SYSTEM_LOADER="$system_loader"
export KE_GPU_WINDOW_FIXTURE_LIBRARY="$fixtures_windows\\khaoz_gpu_window_fixture.dll"
export KE_GPU_STALE_NATIVE_LIBRARY="$fixtures_windows\\khaoz_native_stale_abi_fixture.dll"

# MSBuild refuses a filter with quotes, so the scenarios stand without theirs.
base='Category!=Diagnostic'
destroy='FullyQualifiedName~.DestroyRefusalsTellTheWindowHostWhatToDo'
loader='FullyQualifiedName~.CandidateNativeAssetRefusalsCarryTheirIdentifiers'
startup='FullyQualifiedName~.PinnedStartupReportsLibraryAndDriverRefusals'
pipeline='DisplayName!~missing-pipeline-export'
bootstrap='DisplayName!~missing-loader-bootstrap'
wait="$base&VulkanFixture=Required&FullyQualifiedName!~.DestroyRefusalsTellTheWindowHostWhatToDo"
additional="$base&(VulkanFixture=Window|$destroy|($loader&$pipeline&$bootstrap)|($startup&$pipeline))"

run_cases() {
    dotnet test "$project" -c Release --no-build -m:1 --filter "$1" --blame \
        --logger "trx;LogFileName=windows-vulkan-$2.trx" --results-directory "$results" \
        -- RunConfiguration.MaxCpuCount=1 xUnit.ParallelizeTestCollections=false
}

sh scripts/vulkan-suite-discover.sh "$results/all-contracts-discovery.jsonl" "$base" "$project"
sh scripts/vulkan-suite-discover.sh "$results/fixture-discovery.jsonl" "$wait" "$project"
sh scripts/vulkan-suite-discover.sh "$results/fixture-discovery.jsonl" "$additional" "$project"

status=0
KHAOZ_NATIVE_VULKAN_LOADER="$fixtures_windows\\khaoz_gpu_wait_fixture.dll" run_cases "$wait" wait || status=$?
KHAOZ_NATIVE_VULKAN_LOADER="$system_loader" run_cases "$additional" additional || status=$?
python -B scripts/windows-vulkan-fixtures.py check "$results" "$fixtures"
exit "$status"
