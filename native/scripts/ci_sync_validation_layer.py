#!/usr/bin/env python3
"""Install the pinned layer for sync validation on Ubuntu 24.04, or prove that this environment loads it.

The distribution's layer 1.3.275 ignores timeline waits, so it reports correct memory reuse as a hazard.
"""

import ctypes
import hashlib
import os
from pathlib import Path
import subprocess
import sys

VERSION = "1.4.363.1"
ARCHIVE = f"https://sdk.lunarg.com/sdk/download/{VERSION}/linux/vulkansdk-linux-x86_64-{VERSION}.tar.xz"
ARCHIVE_SHA256 = "b7867d8ca658563813af666f34b93db87f1b1c7d9d69d97e924c210c7ba33eb8"
MANIFEST = f"{VERSION}/x86_64/share/vulkan/explicit_layer.d/VkLayer_khronos_validation.json"
LIBRARY = f"{VERSION}/x86_64/lib/libVkLayer_khronos_validation.so"


class InstanceInfo(ctypes.Structure):
    _fields_ = [("type", ctypes.c_uint32), ("next", ctypes.c_void_p), ("flags", ctypes.c_uint32),
                ("application", ctypes.c_void_p), ("layer_count", ctypes.c_uint32),
                ("layers", ctypes.POINTER(ctypes.c_char_p)), ("extension_count", ctypes.c_uint32),
                ("extensions", ctypes.POINTER(ctypes.c_char_p))]


def install(root):
    root.mkdir(exist_ok=True)
    if not (root / LIBRARY).is_file():
        archive = root / "sdk.tar.xz"
        subprocess.run(["curl", "--fail", "--silent", "--show-error", "--location", "--retry", "6", "--retry-all-errors",
                        "--output", archive, ARCHIVE], check=True)
        with archive.open("rb") as file:
            actual = hashlib.file_digest(file, "sha256").hexdigest()
        if actual != ARCHIVE_SHA256:
            sys.exit(f"{ARCHIVE} has SHA-256 {actual}, expected {ARCHIVE_SHA256}")
        subprocess.run(["tar", "-xJf", archive, "-C", root, MANIFEST, LIBRARY], check=True)
        archive.unlink()
    with open(os.environ["GITHUB_ENV"], "a", encoding="utf-8") as environment:
        environment.write(f"SYNC_LAYER_PATH={(root / MANIFEST).parent}\n")


def check(root):
    vulkan = ctypes.CDLL("libvulkan.so.1")
    layers = (ctypes.c_char_p * 1)(b"VK_LAYER_KHRONOS_validation")
    info = InstanceInfo(type=1, layer_count=1, layers=layers)
    instance = ctypes.c_void_p()
    status = vulkan.vkCreateInstance(ctypes.byref(info), None, ctypes.byref(instance))
    if status != 0:
        sys.exit(f"vkCreateInstance returned {status} with the validation layer")
    maps = Path("/proc/self/maps").read_text(encoding="utf-8").splitlines()
    loaded = {line.split(maxsplit=5)[5] for line in maps if "libVkLayer_khronos_validation" in line}
    vulkan.vkDestroyInstance(instance, None)
    expected = str((root / LIBRARY).resolve())
    if loaded != {expected}:
        sys.exit(f"The loader took the validation layer {sorted(loaded)}, expected {expected}")
    print(f"Sync validation uses layer {VERSION} from {expected}")


if __name__ == "__main__":
    commands = {"install": install, "check": check}
    if len(sys.argv) != 2 or sys.argv[1] not in commands:
        sys.exit(f"usage: {sys.argv[0]} install|check")
    commands[sys.argv[1]](Path(os.environ["RUNNER_TEMP"]) / "sync-validation-layer")
