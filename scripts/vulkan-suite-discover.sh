#!/bin/sh
set -eu

output=$1
filter=$2
shift 2
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

if KE_VULKAN_SUITE_EVIDENCE='' dotnet test "$@" -c Release --no-build -m:1 --filter "$filter" \
    --list-tests --diag "$scratch/discovery.log" -- xUnit.InternalDiagnosticMessages=true > "$scratch/console.log" 2>&1; then
    "${VULKAN_SUITE_PYTHON:-python3}" -B "$(dirname "$0")/vulkan_suite_discovery.py" "$scratch" >> "$output"
else
    status=$?
    tail -n 40 "$scratch/console.log" >&2
    exit "$status"
fi
