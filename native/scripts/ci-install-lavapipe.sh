#!/bin/sh
set -eu

snapshot=20261128T000000Z
# snapshot.ubuntu.com returns transient 503s, so failed fetches retry with apt's backoff.
retries=Acquire::Retries=6
sudo apt-get -o "$retries" --snapshot "$snapshot" update
set --
for package in libvulkan1 mesa-vulkan-drivers vulkan-validationlayers; do
    version=$(apt-cache madison "$package" | awk -F '|' 'NR == 1 { gsub(/ /, "", $2); print $2 }')
    test -n "$version"
    set -- "$@" "$package=$version"
done
sudo apt-get -o "$retries" --snapshot "$snapshot" install -y --no-install-recommends --allow-downgrades "$@"

icd=$(dpkg -L mesa-vulkan-drivers | awk '/\/lvp_icd[^/]*\.json$/ { print; exit }')
layer=$(dpkg -L vulkan-validationlayers | awk '/\/VkLayer_khronos_validation\.json$/ { print; exit }')
test -f "$icd"
test -f "$layer"
{
    printf 'VK_DRIVER_FILES=%s\n' "$icd"
    printf 'VK_LAYER_PATH=%s\n' "$(dirname "$layer")"
} >> "${GITHUB_ENV:?}"
