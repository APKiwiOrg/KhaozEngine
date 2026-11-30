#!/bin/sh
set -eu

manifest="$(dirname "$0")/lavapipe-packages.txt"
: "${RUNNER_TEMP:?}"
cache="$RUNNER_TEMP/lavapipe-debs"
mkdir -p "$cache"
pending=
trap 'if [ -n "$pending" ]; then rm -f -- "$pending"; fi' EXIT

verify() {
    digest=$(sha256sum "$2")
    if [ "${digest%% *}" != "$1" ]; then
        echo "Lavapipe package checksum mismatch: $2" >&2
        exit 1
    fi
}

set --
while read -r package version sha url extra; do
    case "$package" in ''|\#*) continue ;; esac
    if [ -z "$version" ] || [ -z "$sha" ] || [ -z "$url" ] || [ -n "$extra" ]; then
        echo "Invalid lavapipe package entry: $package" >&2
        exit 1
    fi
    deb="$cache/${url##*/}"
    if [ -f "$deb" ]; then
        verify "$sha" "$deb"
    else
        pending=$(mktemp "$cache/.download.XXXXXX")
        curl --fail --silent --show-error --location --retry 6 --retry-all-errors \
            --connect-timeout 15 --max-time 480 --retry-max-time 600 --output "$pending" "$url"
        verify "$sha" "$pending"
        mv -- "$pending" "$deb"
        pending=
    fi
    if [ "$package" = libvulkan1 ]; then
        installed=$(dpkg-query -W -f='${db:Status-Status} ${Version}' "$package" 2>/dev/null || true)
        if [ "$installed" = "installed $version" ]; then
            continue
        fi
    fi
    set -- "$@" "$deb"
done < "$manifest"
test "$#" -ne 0

sudo apt-get -o Acquire::Retries=6 update
sudo apt-get -o Acquire::Retries=6 install -y --no-install-recommends --allow-downgrades "$@"

icd=$(dpkg -L mesa-vulkan-drivers | awk '/\/lvp_icd[^\/]*\.json$/ { print; exit }')
layer=$(dpkg -L vulkan-validationlayers | awk '/\/VkLayer_khronos_validation\.json$/ { print; exit }')
test -f "$icd"
test -f "$layer"
{
    printf 'VK_DRIVER_FILES=%s\n' "$icd"
    printf 'VK_LAYER_PATH=%s\n' "$(dirname "$layer")"
} >> "${GITHUB_ENV:?}"
