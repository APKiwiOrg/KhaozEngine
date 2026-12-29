#!/bin/sh
# ccache runs this in front of `COMPILER ... -E -o FILE SOURCE` and compares FILE.
# Expanded text alone hides a moved column, and the text before expansion alone hides a changed -D, so FILE gets both.
set -eu
output='' previous=''
for argument; do
    if [ "$previous" = -o ]; then output=$argument; fi
    previous=$argument
done
"$@" -frewrite-includes
mv "$output" "$output.source"
"$@"
cat "$output.source" >> "$output"
rm "$output.source"
