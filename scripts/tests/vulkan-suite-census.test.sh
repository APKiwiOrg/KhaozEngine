#!/bin/sh
set -eu

cd "$(dirname "$0")/../.."
scratch=$(mktemp -d "${TMPDIR:-/tmp}/vulkan-census.XXXXXX")
trap 'rm -rf -- "$scratch"' EXIT
mkdir "$scratch/comparison"
project=KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj
fixture=KhaozEngine.Tests.Render3D.CandidateScenePreflightTests.SceneRefusesTheCandidatesFixtureLimitedFragmentStorage
control=KhaozEngine.Tests.Render3D.HostCoverageMapTests.Format_one_roundtrips_canonically
mesh=KhaozEngine.Tests.Render3D.MeshPrimitivesTests.Primitive_Normals_Are_Unit_Length
renderer=KhaozEngine.Tests.Gpu.NativeRendererParityTests.PairedCaptureChecksTheRealPacketsBeforeRecordingNative
pixels=KhaozEngine.Tests.Gpu.PairedPixelComparisonTests.EqualRgbaFramesHaveNoDifference
catalog=KhaozEngine.Tests.Catalog.Authoring.BundleTests.ASchemaFieldTheSchemaRefusesNamesItsRuleAndField
shard=$(python3 scripts/gpu-test-shards.py filter vulkan-native render-12)
stock="(Category!=LiveSocket&Category!=Diagnostic)&((($shard)&(FullyQualifiedName=$fixture|FullyQualifiedName=$control|FullyQualifiedName=$mesh))|FullyQualifiedName~$renderer|FullyQualifiedName=$pixels)"
device_cases='FullyQualifiedName~NativeFramePacketTests.WriterRoundTripsThroughNativePrepare|FullyQualifiedName~NativeSceneRendererTests.Vulkan|FullyQualifiedName~NativeSceneRendererTests.WarmVulkan'
driver_free="(Category=Native|Category=PhysicsParity)&VulkanFixture!=Required&GpuCandidate!=Required&($device_cases)"
candidate="($device_cases)&GpuCandidate=Required"
comparison=$(python3 scripts/gpu-test-shards.py comparison-filter "$stock")

run() {
    env -u KE_NATIVE_TESTS -u KE_VULKAN_TEST_PROVIDER -u KE_VULKAN_SUITE_EVIDENCE \
        -u KE_VULKAN_SUITE_LOADER -u KE_NATIVE_RENDER_TESTS "$@"
}

run dotnet test "$project" -c Release --no-build --filter "$stock" \
    --logger 'trx;LogFileName=stock.trx' --results-directory "$scratch"
run sh scripts/vulkan-suite-discover.sh "$scratch/discovery.jsonl" "$comparison" "$project"
run env KE_NATIVE_TESTS=1 sh scripts/vulkan-suite-discover.sh "$scratch/driver-free.jsonl" "$driver_free" "$project"
run env KE_NATIVE_TESTS=1 sh scripts/vulkan-suite-discover.sh "$scratch/candidate.jsonl" "$candidate" "$project"
run dotnet test "$project" -c Release --no-build --filter "$comparison" \
    --logger 'trx;LogFileName=comparison.trx' --results-directory "$scratch/comparison"
catalog_project=KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj
run sh scripts/vulkan-suite-discover.sh "$scratch/discovery.jsonl" "FullyQualifiedName=$catalog" "$catalog_project"
run dotnet test "$catalog_project" -c Release --no-build --filter "FullyQualifiedName=$catalog" \
    --logger 'trx;LogFileName=catalog.trx' --results-directory "$scratch/comparison"
python3 -B - "$scratch" "$fixture" "$control" "$mesh" "$catalog" "$renderer" "$pixels" <<'PY'
from collections import Counter
from pathlib import Path
import runpy
import sys
from unittest.mock import patch

sys.path.insert(0, "scripts")
from vulkan_suite_results import discoveries, reconcile, result_rows

directory = Path(sys.argv[1])
fixture, control, mesh, catalog, renderer, pixels = sys.argv[2:]
stock = list(result_rows([directory / "stock.trx"]))
renderer_rows = [row for row in stock if row["method"] == renderer]
assert renderer_rows and {row["outcome"] for row in renderer_rows} == {"NotExecuted"}
assert Counter((row["method"], row["outcome"]) for row in stock if row["method"] != renderer) == {
    (fixture, "NotExecuted"): 1, (control, "Passed"): 1, (mesh, "Passed"): 14, (pixels, "Passed"): 1}

driver_free = discoveries(directory / "driver-free.jsonl")
assert not driver_free, driver_free
candidate = discoveries(directory / "candidate.jsonl")
render3d = "KhaozEngine.Tests.Render3D."
assert {method for _, method, _, _ in candidate} == {
    render3d + "NativeFramePacketTests.WriterRoundTripsThroughNativePrepare",
    render3d + "NativeSceneRendererTests.VulkanFramePreparesThePacketAndRefusesUnportedRecording",
    render3d + "NativeSceneRendererTests.VulkanSceneResolvesItsRegisteredProgram",
    render3d + "NativeSceneRendererTests.VulkanSceneMirrorsSupportedAssetsAndKeepsGapLoads",
    render3d + "NativeSceneRendererTests.WarmVulkanBackHalfAllocatesNoManagedBytes",
}, candidate

comparison = directory / "comparison"
rows = list(result_rows(sorted(comparison.glob("*.trx"))))
inventory = discoveries(directory / "discovery.jsonl")
assert Counter((row["method"], row["outcome"]) for row in rows) == {
    (control, "Passed"): 1, (mesh, "Passed"): 14, (catalog, "Passed"): 8, (pixels, "Passed"): 1}
census = reconcile(inventory, rows)
assert not any(census.values()), census
receipt = runpy.run_path("scripts/vulkan-suite-evidence.py")["receipt"]
roster = {"gpu_hosts": [], "positive": [], "required": {}, "skips": []}
with patch.dict(receipt.__globals__, {"observations": lambda *_: []}):
    for provider in ("control", "candidate"):
        proof = receipt(provider, directory, comparison, directory / "discovery.jsonl", None, "strict", "focused", roster)
        assert not proof["problems"], proof
print(f"Vulkan fixture selection, census and receipts passed ({len(rows)} managed, {len(candidate)} candidate facts)")
PY
