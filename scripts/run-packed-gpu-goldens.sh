#!/usr/bin/env bash
set -euo pipefail

runtime=$(cygpath -am "$RUNNER_TEMP")
python -B scripts/run-packed-gpu-goldens.py windows \
    --feed "$runtime/qualified-desktop-feed" --feed-sha256 "$PACKED_FEED_SHA256" \
    --work "$runtime/packed-goldens" --results TestResults \
    --fixtures "$runtime/packed-inputs" --inputs-sha256 "$PACKED_INPUTS_SHA256" \
    --reference "$runtime/vulkan-reference" --reference-sha256 "$PACKED_REFERENCE_SHA256" \
    --suite-sha256 "$PACKED_SUITE_SHA256" | tee -a "$GITHUB_STEP_SUMMARY"
