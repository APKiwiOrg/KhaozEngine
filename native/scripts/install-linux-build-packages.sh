#!/bin/bash
set -euo pipefail

case "${2:-manylinux}" in
    manylinux)
        package_lists=linux-packages
        # Drop mirrors at or below 150 kB/s for 15 seconds to catch the observed 59 to 126 kB/s stalls.
        install=(dnf -y --setopt=minrate=150000 --setopt=timeout=15 install)
        ;;
    ubuntu)
        package_lists=linux-lint-packages
        install=(apt-get install -y)
        ;;
    *) exit 2 ;;
esac
directory=$(dirname "$0")/../ci/$package_lists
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
    unique=()
    while IFS= read -r package; do
        unique+=("$package")
    done < <(printf '%s\n' "${packages[@]}" | LC_ALL=C sort -u)
    "${install[@]}" "${unique[@]}"
fi
