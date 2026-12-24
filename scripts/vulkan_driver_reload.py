"""Open Vulkan instances one after another in one process and count how often the driver library comes and goes."""

import ctypes
import json
from pathlib import Path
import sys

# More than the 26 to 28 after which NVIDIA's driver no longer loads.
INSTANCES = 40
STRUCTURE_TYPE_INSTANCE_CREATE_INFO = 1


class InstanceCreateInfo(ctypes.Structure):
    _fields_ = [("type", ctypes.c_uint32), ("next", ctypes.c_void_p), ("flags", ctypes.c_uint32),
                ("application", ctypes.c_void_p), ("layer_count", ctypes.c_uint32), ("layers", ctypes.c_void_p),
                ("extension_count", ctypes.c_uint32), ("extensions", ctypes.c_void_p)]


def library_stem(manifest):
    """The start of the driver's file name, because the process maps libGLX_nvidia.so.0 under its version."""
    name = json.loads(Path(manifest).read_text(encoding="utf-8"))["ICD"]["library_path"]
    return Path(name).name.partition(".so")[0] + ".so"


def is_loaded(stem):
    return any(line.rpartition("/")[2].startswith(stem) for line in Path("/proc/self/maps").read_text().splitlines())


def count_reloads(loader, driver_is_loaded):
    info, instance = InstanceCreateInfo(type=STRUCTURE_TYPE_INSTANCE_CREATE_INFO), ctypes.c_void_p()
    seen = {"opened": 0, "loads": 0, "unloads": 0, "refused": None}
    before = driver_is_loaded()
    for _ in range(INSTANCES):
        if result := loader.vkCreateInstance(ctypes.byref(info), None, ctypes.byref(instance)):
            return {**seen, "refused": result}
        during = driver_is_loaded()
        loader.vkDestroyInstance(instance, None)
        after = driver_is_loaded()
        seen["opened"] += 1
        seen["loads"] += during and not before
        seen["unloads"] += during and not after
        before = after
    return seen


if __name__ == "__main__":
    stem = library_stem(sys.argv[2])
    print(json.dumps(count_reloads(ctypes.CDLL(sys.argv[1]), lambda: is_loaded(stem))))
