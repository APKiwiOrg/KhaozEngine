#!/bin/bash
# Run the sanitizer build's tests and require every listed one.
set -euxo pipefail
: "${SANITIZER_PRESET:?}" "${DOMAINS:?}"
cd "$(dirname "$0")/.."
results="$PWD/out/build/$SANITIZER_PRESET/ctest.xml"
ctest -LE gpu-driver -j 4 --preset "$SANITIZER_PRESET" --no-tests=error --output-junit "$results"
python3 -B scripts/check-required-tests.py "$results" --suite ctest "--domains=$DOMAINS"
python3 -B scripts/check-required-tests.py "$results" --suite ctest-gpu-abi
