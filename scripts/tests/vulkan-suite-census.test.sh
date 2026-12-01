#!/bin/sh
set -eu

cd "$(dirname "$0")/../.."
scratch=$(mktemp -d "${TMPDIR:-/tmp}/vulkan-census.XXXXXX")
trap 'rm -rf -- "$scratch"' EXIT
project=KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj
fixture=KhaozEngine.Tests.Render3D.CandidateScenePreflightTests.SceneRefusesTheCandidatesFixtureLimitedFragmentStorage
control=KhaozEngine.Tests.Render3D.HostCoverageMapTests.Format_one_roundtrips_canonically
mesh=KhaozEngine.Tests.Render3D.MeshPrimitivesTests.Primitive_Normals_Are_Unit_Length
catalog=KhaozEngine.Tests.Catalog.Authoring.BundleTests.ASchemaFieldTheSchemaRefusesNamesItsRuleAndField
shard=$(python3 scripts/gpu-test-shards.py filter vulkan-native render-12)
stock="(Category!=LiveSocket&Category!=Diagnostic)&($shard)&(FullyQualifiedName=$fixture|FullyQualifiedName=$control|FullyQualifiedName=$mesh)"
comparison=$(python3 scripts/gpu-test-shards.py comparison-filter "$stock")

run() {
    env -u KE_NATIVE_TESTS -u KE_VULKAN_TEST_PROVIDER -u KE_VULKAN_SUITE_EVIDENCE \
        -u KE_VULKAN_SUITE_LOADER "$@"
}

run dotnet test "$project" -c Release --no-build --filter "$stock" \
    --logger 'trx;LogFileName=stock.trx' --results-directory "$scratch"
run sh scripts/vulkan-suite-discover.sh "$scratch/discovery.jsonl" "$comparison" "$project"
run dotnet test "$project" -c Release --no-build --filter "$comparison" \
    --logger 'trx;LogFileName=comparison.trx' --results-directory "$scratch"
catalog_project=KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj
run sh scripts/vulkan-suite-discover.sh "$scratch/discovery.jsonl" "FullyQualifiedName=$catalog" "$catalog_project"
run dotnet test "$catalog_project" -c Release --no-build --filter "FullyQualifiedName=$catalog" \
    --logger 'trx;LogFileName=catalog.trx' --results-directory "$scratch"
python3 -B - "$scratch" "$fixture" "$control" "$mesh" "$catalog" <<'PY'
from collections import Counter
from pathlib import Path
import sys

sys.path.insert(0, "scripts")
from vulkan_suite_results import discoveries, reconcile, result_rows

directory = Path(sys.argv[1])
fixture, control, mesh, catalog = sys.argv[2:]
stock = list(result_rows([directory / "stock.trx"]))
assert Counter((row["method"], row["outcome"]) for row in stock) == {
    (fixture, "NotExecuted"): 1, (control, "Passed"): 1, (mesh, "Passed"): 14}

rows = list(result_rows([directory / "comparison.trx", directory / "catalog.trx"]))
inventory = discoveries(directory / "discovery.jsonl")
assert Counter((row["method"], row["outcome"]) for row in rows) == {
    (control, "Passed"): 1, (mesh, "Passed"): 14, (catalog, "Passed"): 8}
census = reconcile(inventory, rows)
assert not any(census.values()), census
print(f"Vulkan fixture selection and census passed ({len(rows)} discovered and executed)")
PY
