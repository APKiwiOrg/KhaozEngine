#!/bin/bash
# ccache runs this in front of `COMPILER ... -E -o FILE SOURCE` and compares FILE, except for lines that look like
# distcc's marks. FILE therefore ends with a digest of the arguments and of the text before and after expansion.
set -euo pipefail
output='' previous='' compared=()
for argument; do
    if [[ $previous == -o ]]; then output=$argument; else compared+=("$argument"); fi
    previous=$argument
done
trap 'rm -f "$output.source"' EXIT
"$@" -frewrite-includes
mv "$output" "$output.source"
"$@"
digest=$(cat <(printf '%s\n' "${compared[@]}") "$output" "$output.source" | sha256sum)
printf '\n%s\n' "$digest" >> "$output"
