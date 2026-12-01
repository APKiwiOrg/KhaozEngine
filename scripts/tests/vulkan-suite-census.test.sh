#!/bin/sh
set -eu

cd "$(dirname "$0")/../.."
scratch=$(mktemp -d "${TMPDIR:-/tmp}/vulkan-census.XXXXXX")
trap 'rm -rf -- "$scratch"' EXIT
project=KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj
fixture=KhaozEngine.Tests.Render3D.CandidateScenePreflightTests.SceneRefusesTheCandidatesFixtureLimitedFragmentStorage
control=KhaozEngine.Tests.Render3D.HostCoverageMapTests.Format_one_roundtrips_canonically
shard=$(python3 scripts/gpu-test-shards.py filter vulkan-native render-12)
stock="(Category!=LiveSocket&Category!=Diagnostic)&($shard)&(FullyQualifiedName=$fixture|FullyQualifiedName=$control)"
comparison=$(python3 scripts/gpu-test-shards.py comparison-filter "$stock")

run() {
    env -u KE_NATIVE_TESTS -u KE_VULKAN_TEST_PROVIDER -u KE_VULKAN_SUITE_EVIDENCE \
        -u KE_VULKAN_SUITE_LOADER dotnet test "$project" -c Release --no-build "$@"
}

run --filter "$stock" --logger 'trx;LogFileName=stock.trx' --results-directory "$scratch"
run --filter "$comparison" --list-tests > "$scratch/discovery.log"
run --filter "$comparison" --logger 'trx;LogFileName=comparison.trx' --results-directory "$scratch"
python3 -B - "$scratch" "$fixture" "$control" <<'PY'
from pathlib import Path
import sys

sys.path.insert(0, "scripts")
from vulkan_suite_results import discoveries, reconcile, result_rows

directory, fixture, control = Path(sys.argv[1]), sys.argv[2], sys.argv[3]
stock = list(result_rows([directory / "stock.trx"]))
assert sorted((row["method"], row["outcome"]) for row in stock) == sorted(
    [(fixture, "NotExecuted"), (control, "Passed")]), stock

rows = list(result_rows([directory / "comparison.trx"]))
inventory = discoveries(directory / "discovery.log")
assert set(inventory) == {("KhaozEngine.Render.Tests", control)}, inventory
assert [(row["method"], row["outcome"]) for row in rows] == [(control, "Passed")], rows
assert reconcile(inventory, rows) == {"missing": [], "unexpected": [], "deferred": []}
print("Vulkan fixture selection and census passed")
PY
