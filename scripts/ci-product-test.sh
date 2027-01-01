#!/usr/bin/env bash
# Exercise the selected assemblies from the existing Release outputs.
set -euo pipefail
: "${RUNNER_TEMP:?}"
mode=${1:?test mode is required}
results="$RUNNER_TEMP/product-ci-results/$mode"
selection=obj/ci-product/selection.json

run_test() {
  local assembly=$1 filter=$2 name=$3
  dotnet test "$assembly/$assembly.csproj" -c Release --no-build --no-restore --filter "$filter" \
    --logger "trx;LogFileName=$name.trx" --results-directory "$results"
}

# A covered project leaves out exactly what NATIVE_FILTER in native/scripts/run-managed-tests.py takes.
test_projects() {
  local suite=$1 roots=$2 part filter status=0
  for part in covered default; do
    filter='Category!=LiveSocket&Category!=Diagnostic&NativeRendererGpu!=Required'
    if [[ "$part" == covered ]]; then
      filter="$filter&((Category!=Native&Category!=NativePhysics)|VulkanFixture=Required|GpuCandidate=Required)"
    fi
    if [[ -f "obj/ci-product/$suite-$part.slnx" ]]; then
      dotnet test "obj/ci-product/$suite-$part.slnx" -c Release --no-build --no-restore \
        --filter "$filter" --logger trx --results-directory "$results" || status=$?
    fi
  done
  jq -r --arg roots "$roots" '.[$roots][] | split("/")[-1] | sub("\\.csproj$"; "")' "$selection" \
    | xargs python3 -B scripts/ci-product-trx.py "$results" || status=1
  return "$status"
}

case "$mode" in
  product) test_projects tests test_roots ;;
  arm64) test_projects arm64-tests arm64_test_roots ;;
  determinism)
    assembly=${2:?determinism assembly is required}
    case "$assembly" in
      KhaozEngine.Foundation.Tests) filter='FullyQualifiedName~DeterministicFp' ;;
      KhaozEngine.FloatingPoint.Tests) filter='FullyQualifiedName~DeterministicFp|FullyQualifiedName~FannedOutDeterminism' ;;
      *) exit 2 ;;
    esac
    for tier in 0 1; do
      name="$assembly-tier-$tier"
      DOTNET_TieredCompilation=$tier run_test "$assembly" "$filter" "$name"
      python3 -B scripts/ci-product-trx.py --require-all "$results/$name.trx" "$assembly"
    done
    ;;
  water-kernel)
    filter='Category=WaterKernelContract&FullyQualifiedName!~TileWaterPrismCensusTests'
    for tier in 0 1; do
      DOTNET_TieredCompilation=$tier run_test KhaozEngine.TileWorld.Physics.Tests "$filter" "physics-tier-$tier"
      DOTNET_TieredCompilation=$tier run_test KhaozEngine.TileWorld.Physics.FloatingPoint.Tests "$filter" "fp-tier-$tier"
      python3 -B scripts/check-water-kernel-trx.py "$results/physics-tier-$tier.trx" "$results/fp-tier-$tier.trx"
    done
    ;;
  sql-*)
    assembly=${2:?SQL test assembly is required}
    run_test "$assembly" "${3:?SQL test filter is required}" "$mode"
    python3 -B scripts/ci-product-trx.py --require-all "$results/$mode.trx" "$assembly"
    ;;
  *) exit 2 ;;
esac
