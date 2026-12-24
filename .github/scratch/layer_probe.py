"""Create a Vulkan instance with the Khronos layer through one loader and say where the layer came from."""
import ctypes
from ctypes import POINTER, byref, c_char_p, c_uint32, c_void_p
import json
import sys

LAYER = b"VK_LAYER_KHRONOS_validation"


class Application(ctypes.Structure):
    _fields_ = [("type", c_uint32), ("next", c_void_p), ("name", c_char_p), ("version", c_uint32), ("engine", c_char_p),
                ("engine_version", c_uint32), ("api", c_uint32)]


class Instance(ctypes.Structure):
    _fields_ = [("type", c_uint32), ("next", c_void_p), ("flags", c_uint32), ("application", POINTER(Application)),
                ("layers", c_uint32), ("layer_names", POINTER(c_char_p)), ("extensions", c_uint32),
                ("extension_names", POINTER(c_char_p))]


kernel = ctypes.WinDLL("kernel32", use_last_error=True)
kernel.GetModuleHandleW.restype = c_void_p
kernel.GetModuleHandleW.argtypes = [ctypes.c_wchar_p]
kernel.GetModuleFileNameW.argtypes = [c_void_p, ctypes.c_wchar_p, c_uint32]


def module(name):
    handle = kernel.GetModuleHandleW(name)
    if not handle:
        return None
    path = ctypes.create_unicode_buffer(1024)
    kernel.GetModuleFileNameW(handle, path, 1024)
    return path.value


loader = ctypes.WinDLL(sys.argv[1])
application = Application(type=0, api=(1 << 22) | (3 << 12))
create = Instance(type=1, application=ctypes.pointer(application), layers=1, layer_names=(c_char_p * 1)(LAYER))
instance = c_void_p()
result = loader.vkCreateInstance(byref(create), None, byref(instance))
print(json.dumps({"result": result, "loader": module("vulkan-1.dll"), "layer": module("VkLayer_khronos_validation.dll")}))
