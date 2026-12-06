#!/usr/bin/env bash
set -euo pipefail

arch=$(dpkg --print-architecture)
test "$arch" = "$1"
case "$arch" in
  amd64) multiarch=x86_64-linux-gnu ;;
  arm64) multiarch=aarch64-linux-gnu ;;
  *) exit 2 ;;
esac

probe_dir=$(cd "$(dirname "$0")" && pwd)
profile=$(mktemp -d "${RUNNER_TEMP:?}/vulkan-profile.XXXXXX")
mkdir "$profile/layers"
snapshot=https://snapshot.ubuntu.com/ubuntu/20261206T120000Z
sources=$profile/resolute.list
printf 'deb [check-valid-until=no signed-by=/usr/share/keyrings/ubuntu-archive-keyring.gpg] %s %s main universe\n' \
  "$snapshot" resolute "$snapshot" resolute-updates "$snapshot" resolute-security > "$sources"
apt_options=(-o "Dir::Etc::sourcelist=$sources" -o Dir::Etc::sourceparts=-)
sudo apt-get "${apt_options[@]}" update
sudo apt-get "${apt_options[@]}" install -y --no-install-recommends --allow-downgrades \
  cmake ninja-build libsdl3-dev libvulkan-dev=1.4.341.0-1 libvulkan1=1.4.341.0-1 libx11-dev \
  mesa-vulkan-drivers=26.2.4-1ubuntu1~26.04.1 vulkan-validationlayers=1.4.341.0-1 weston xauth xvfb

printf 'apt-snapshot=%s\narchitecture=%s\n' "$snapshot" "$arch"
git rev-parse HEAD
uname -srm
dpkg-query -W libvulkan1 mesa-vulkan-drivers vulkan-validationlayers libsdl3-dev weston xvfb
sha256sum --strict --check "$probe_dir/linux-$arch.sha256"
cat "$probe_dir/linux-$arch.sha256"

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
