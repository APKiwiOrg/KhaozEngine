"""Print the instance extensions that one Vulkan loader offers with the drivers of this machine."""

import ctypes
import json
import sys


class Extension(ctypes.Structure):
    _fields_ = [("name", ctypes.c_char * 256), ("version", ctypes.c_uint32)]


def extensions(loader):
    query = ctypes.CDLL(loader).vkEnumerateInstanceExtensionProperties
    count, rows = ctypes.c_uint32(), None
    for _ in range(2):
        if result := query(None, ctypes.byref(count), rows):
            raise OSError(f"vkEnumerateInstanceExtensionProperties returned {result}")
        rows = (Extension * count.value)() if rows is None else rows
    return sorted(row.name.decode() for row in rows[:count.value])


if __name__ == "__main__":
    print(json.dumps(extensions(sys.argv[1])))
