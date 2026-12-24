"""Open Vulkan instances one after another in one process and count how often the driver library comes and goes."""

from collections import Counter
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


def loaded_libraries():
    files = {line.rpartition("/")[2] for line in Path("/proc/self/maps").read_text().splitlines()}
    return {name for name in files if ".so" in name}


def count_reloads(loader, driver, libraries):
    """The loads and unloads of the driver, and every library that went away with an instance."""
    info, instance = InstanceCreateInfo(type=STRUCTURE_TYPE_INSTANCE_CREATE_INFO), ctypes.c_void_p()
    loads, unloads, opened, refused = Counter(), Counter(), 0, None
    before = libraries()
    for opened in range(1, INSTANCES + 1):
        if refused := loader.vkCreateInstance(ctypes.byref(info), None, ctypes.byref(instance)) or None:
            opened -= 1
            break
        during = libraries()
        loader.vkDestroyInstance(instance, None)
        after = libraries()
        loads.update(during - before)
        unloads.update(during - after)
        before = after
    loads_of_driver, unloads_of_driver = (sum(count for name, count in counts.items() if name.startswith(driver))
                                          for counts in (loads, unloads))
    return {"opened": opened, "loads": loads_of_driver, "unloads": unloads_of_driver, "refused": refused,
            "unloaded": dict(unloads)}


if __name__ == "__main__":
    print(json.dumps(count_reloads(ctypes.CDLL(sys.argv[1]), library_stem(sys.argv[2]), loaded_libraries)))
