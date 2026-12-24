#!/usr/bin/env bash
set -euo pipefail

arch=$(dpkg --print-architecture)
test "$arch" = "$1"
mode=${2:-window}
case "$mode" in
  window) ;;
  --headless) test "$arch" = arm64 ;;
  *) exit 2 ;;
esac
archive_variant=$arch
case "$arch" in
  amd64) multiarch=x86_64-linux-gnu; archive_variant=amd64v3 ;;
  arm64) multiarch=aarch64-linux-gnu ;;
  *) exit 2 ;;
esac

probe_dir=$(cd "$(dirname "$0")" && pwd)
profile=$(mktemp -d "${RUNNER_TEMP:?}/vulkan-profile.XXXXXX")
mkdir "$profile/layers"
snapshot=https://snapshot.ubuntu.com/ubuntu/20261206T120000Z
sources=$profile/resolute.list
write_sources() {
  local archive=$1 options=$2
  printf 'deb [%s] %s %s main universe\n' \
    "$options" "$archive" resolute "$options" "$archive" resolute-updates "$options" "$archive" resolute-security > "$sources"
}
signing=signed-by=/usr/share/keyrings/ubuntu-archive-keyring.gpg
write_sources "$snapshot" "check-valid-until=no $signing"
apt_options=(-o "Dir::Etc::sourcelist=$sources" -o Dir::Etc::sourceparts=-)
if [[ "$arch" == amd64 ]]; then
  apt_options+=(-o "APT::Architecture-Variants=$archive_variant")
fi
mesa=26.2.4-1ubuntu1~26.04.1
manifest=$probe_dir/linux-$archive_variant.sha256
if [[ "$mode" == --headless ]]; then
  # Mesa 26.2.4 to 26.2.6 report a cut pipeline cache header, and the headless routes test that cache.
  # https://gitlab.freedesktop.org/mesa/mesa/-/commit/2e1898729c9cb2c614e2027f61c2fc4702d200a6
  mesa=26.0.3-1ubuntu1
  manifest=$probe_dir/linux-$archive_variant-headless.sha256
fi
vulkan_runtime=(
  libvulkan1=1.4.341.0-1
  "mesa-vulkan-drivers=$mesa"
  vulkan-validationlayers=1.4.341.0-1
)
archive=$snapshot
packages=(libvulkan1 mesa-vulkan-drivers vulkan-validationlayers)
if [[ "$mode" == --headless ]]; then
  apt_options+=(-o APT::Update::Error-Mode=any -o Acquire::Retries=3 -o Acquire::https::Timeout=20)
  install_runtime() {
    sudo apt-get "${apt_options[@]}" update &&
      sudo apt-get "${apt_options[@]}" install -y --no-install-recommends --allow-downgrades --reinstall "${vulkan_runtime[@]}"
  }
  if ! install_runtime; then
    archive=https://ports.ubuntu.com/ubuntu-ports
    printf 'Snapshot unavailable. Trying the same Vulkan package versions on %s.\n' "$archive" >&2
    write_sources "$archive" "$signing"
    install_runtime
  fi
else
  # SDL development dependencies can require the exact D-Bus version on the current runner.
  sudo apt-get update
  sudo apt-get install -y --no-install-recommends cmake ninja-build libsdl3-dev libx11-dev weston xauth xvfb
  sudo apt-get "${apt_options[@]}" update
  # The runner can already have the same loader version from a different archive variant.
  sudo apt-get "${apt_options[@]}" install -y --no-install-recommends --allow-downgrades --reinstall \
    "${vulkan_runtime[@]}" libvulkan-dev=1.4.341.0-1
  packages+=(libsdl3-dev weston xvfb)
fi

printf 'apt-snapshot=%s\narchitecture=%s\narchive-variant=%s\n' "$snapshot" "$arch" "$archive_variant"
if [[ "$mode" == --headless ]]; then printf 'apt-source=%s\n' "$archive"; fi
git rev-parse HEAD
uname -srm
dpkg-query -W "${packages[@]}"
if ! sha256sum --strict --check "$manifest"; then
  while read -r expected file; do
    if checksum=$(sha256sum -- "$file"); then
      actual=${checksum%% *}
    else
      actual=unavailable
    fi
    if [[ "$expected" != "$actual" ]]; then
      printf '%s: expected SHA-256 %s, actual SHA-256 %s\n' "$file" "$expected" "$actual" >&2
    fi
  done < "$manifest"
  exit 1
fi
cat "$manifest"

python3 -B - "$profile" "/usr/lib/$multiarch" <<'PY'
import json
import sys
from pathlib import Path

profile, libraries = map(Path, sys.argv[1:])
icd = json.loads(Path("/usr/share/vulkan/icd.d/lvp_icd.json").read_text())
layer = json.loads(Path("/usr/share/vulkan/explicit_layer.d/VkLayer_khronos_validation.json").read_text())
icd["ICD"]["library_path"] = str(libraries / "libvulkan_lvp.so")
layer["layer"]["library_path"] = str(libraries / "libVkLayer_khronos_validation.so")
(profile / "lvp_icd.json").write_text(json.dumps(icd) + "\n")
(profile / "layers/VkLayer_khronos_validation.json").write_text(json.dumps(layer) + "\n")
PY
sha256sum "$profile/lvp_icd.json" "$profile/layers/VkLayer_khronos_validation.json"
{
  printf 'VK_DRIVER_FILES=%s/lvp_icd.json\n' "$profile"
  printf 'VK_LAYER_PATH=%s/layers\n' "$profile"
  printf 'KE_WSI_VULKAN_LOADER=/usr/lib/%s/libvulkan.so.1.4.341\n' "$multiarch"
} >> "${GITHUB_ENV:?}"
