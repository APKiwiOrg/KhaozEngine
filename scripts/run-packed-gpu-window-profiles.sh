#!/usr/bin/env bash
set -euo pipefail

: "${KE_PACKED_WINDOW_PROFILES:?}"
read -r -a profiles <<< "$KE_PACKED_WINDOW_PROFILES"
status=0
for profile in "${profiles[@]}"; do
  cell=(python3 -B scripts/run-packed-gpu-cell.py "${KE_PACKED_FEED:?}" "$KE_PACKED_FEED/manifest.json"
        "${KE_PACKED_RID:?}" jit --work "${KE_PACKED_WORK:?}/$profile" --window "$profile")
  case "$profile" in
    linux-*-x11|linux-*-wayland)
      python3 -B native/probes/window-system/run-linux.py "${profile##*-}" -- "${cell[@]}" || status=1
      ;;
    cocoa) "${cell[@]}" || status=1 ;;
    *) exit 2 ;;
  esac
done
exit "$status"
