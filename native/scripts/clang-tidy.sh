#!/bin/sh
# clang-tidy still calls the switch for our own rules experimental, and without it leaves them out in silence.
set -eu
native=$(cd "$(dirname "$0")/.." && pwd)
exec "${CLANG_TIDY:-clang-tidy}" --experimental-custom-checks -quiet "--config-file=$native/.clang-tidy" "$@"
