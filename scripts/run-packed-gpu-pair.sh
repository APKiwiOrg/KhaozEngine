#!/usr/bin/env bash
set -euo pipefail

result=0
for mode in jit aot; do
  "${VULKAN_SUITE_PYTHON:-python3}" -B scripts/run-packed-gpu-cell.py "${KE_PACKED_FEED:?}" \
    "$KE_PACKED_FEED/manifest.json" "${KE_PACKED_RID:?}" "$mode" --work "${KE_PACKED_WORK:?}/$mode" || result=$?
done
exit "$result"
