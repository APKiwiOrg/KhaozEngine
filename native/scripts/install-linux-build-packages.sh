#!/bin/bash
set -euo pipefail

directory=$(dirname "$0")/../ci/linux-packages
IFS=';' read -r -a selected <<< "${1:-}"
packages=()
for domain in core ${selected[@]+"${selected[@]}"}; do
    [[ "$domain" =~ ^[a-z][a-z0-9_]*$ ]] || exit 2
    file="$directory/$domain.txt"
    if [[ -f "$file" ]]; then
        while read -r package || [[ -n "$package" ]]; do
            [[ -z "$package" || "$package" == \#* ]] && continue
            [[ "$package" =~ ^[a-zA-Z0-9][a-zA-Z0-9_.+-]*$ ]] || exit 2
            packages+=("$package")
        done < "$file"
    fi
done
if [[ -n "${packages[0]:-}" ]]; then
    mapfile -t unique < <(printf '%s\n' "${packages[@]}" | LC_ALL=C sort -u)
    dnf -y install "${unique[@]}"
fi
