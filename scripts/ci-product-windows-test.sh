#!/usr/bin/env bash
set -euo pipefail

results="${RUNNER_TEMP:?}/product-ci-results"
plan=obj/ci-product/selection.json
product_filter='Category!=LiveSocket&Category!=Diagnostic&NativeRendererGpu!=Required'
status=0
run_suite() {
  local solution="obj/ci-product/$1.slnx" filter=$2
  if [[ -f "$solution" ]]; then
    dotnet test "$solution" -c Release --no-build --no-restore -maxcpucount:2 --filter "$filter" \
      --logger trx --results-directory "$results" || status=$?
  fi
}
run_suite windows-covered "$product_filter&Category!=Native&Category!=NativePhysics"
run_suite windows-default "$product_filter"
jq -r '.windows_test_roots[] | split("/")[-1] | sub("\\.csproj$"; "")' "$plan" > "$RUNNER_TEMP/windows-test-assemblies"
mapfile -t assemblies < "$RUNNER_TEMP/windows-test-assemblies"
# Native jq can write CRLF when Git Bash redirects its output.
python -B scripts/ci-product-trx.py "$results" "${assemblies[@]%$'\r'}" || status=1
exit "$status"
