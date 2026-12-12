#!/bin/sh
set -eu

if [ "$#" -ne 3 ]; then
    echo "Usage: $0 <sanitized-build-dir> <junit-output> <domains>" >&2
    exit 2
fi

scripts=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
export KE_VULKAN_DEVICE=llvmpipe
export ASAN_OPTIONS=detect_leaks=1:abort_on_error=1 UBSAN_OPTIONS=halt_on_error=1
export LSAN_OPTIONS="suppressions=$scripts/../ci/lavapipe-lsan.supp:exitcode=23"

ctest --test-dir "$1" -L '^gpu-driver$' --timeout 300 --no-tests=error --output-on-failure --output-junit "$2"
python3 -B "$scripts/check-required-tests.py" "$2" --suite ctest-gpu "--domains=$3"
