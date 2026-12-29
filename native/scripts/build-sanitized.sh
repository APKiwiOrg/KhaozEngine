#!/bin/bash
# Build the sanitizer preset inside its pinned image. Nothing of it ships, so it may reuse objects of equal inputs.
set -euxo pipefail
: "${SANITIZER_PRESET:?}" "${DOMAINS:?}" "${CCACHE_DIR:?}"
export CCACHE_COMPILERCHECK=content CCACHE_MAXSIZE=3G CCACHE_UMASK=022
cd "$(dirname "$0")/.."
cmake --preset "$SANITIZER_PRESET" -DKHAOZ_NATIVE_DOMAINS="$DOMAINS" \
  -DCMAKE_C_COMPILER_LAUNCHER=ccache -DCMAKE_CXX_COMPILER_LAUNCHER=ccache
ccache --zero-stats
cmake --build --preset "$SANITIZER_PRESET"
ccache --show-stats
