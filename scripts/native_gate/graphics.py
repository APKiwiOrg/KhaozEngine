"""The Vulkan loader, driver and validation layer of this machine."""

from collections import namedtuple
import json
import os
from pathlib import Path
import sys

from .binaries import stamp
from .receipts import write_json
from .tools import PREFIXES

DRIVER = "vulkan/icd.d/MoltenVK_icd.json"
LAYER = "share/vulkan/explicit_layer.d/VkLayer_khronos_validation.json"
# The portability subset structures of MoltenVK are unknown to the validation layer.
IGNORED = "VUID-VkPhysicalDeviceProperties2-pNext-pNext,VUID-VkDeviceCreateInfo-pNext-pNext"

Vulkan = namedtuple("Vulkan", "loader environment files")


def find_vulkan(folder):
    """Describe the installed Vulkan stack, or return None when there is none."""
    if chosen := os.environ.get("KHAOZ_NATIVE_VULKAN_LOADER"):
        return Vulkan(chosen, {}, {chosen: stamp(chosen)})
    if sys.platform != "darwin":
        return None
    for prefix in PREFIXES:
        loader = prefix / "lib/libvulkan.1.dylib"
        driver = next((path for path in (prefix / "etc" / DRIVER, prefix / "share" / DRIVER) if path.exists()), None)
        layer = prefix / LAYER
        if loader.exists() and driver and layer.exists():
            files = {}
            for manifest, section in ((driver, "ICD"), (layer, "layer")):
                files.update(_absolute_manifest(manifest, section, folder, prefix / "lib"))
            files[str(loader)] = stamp(loader)
            driver_manifest = str(folder / driver.name)
            return Vulkan(str(loader), {
                "KHAOZ_NATIVE_VULKAN_LOADER": str(loader), "DYLD_FALLBACK_LIBRARY_PATH": str(prefix / "lib"),
                "VK_DRIVER_FILES": driver_manifest, "VK_ICD_FILENAMES": driver_manifest, "VK_LAYER_PATH": str(folder),
                "VK_KHRONOS_VALIDATION_MESSAGE_ID_FILTER": IGNORED,
            }, files)
    return None


def _absolute_manifest(source, section, folder, libraries):
    """Copy a manifest whose library path is relative to its own folder, and return the library it names."""
    manifest = json.loads(source.read_text(encoding="utf-8"))
    library = (libraries / Path(manifest[section]["library_path"]).name).resolve()
    manifest[section]["library_path"] = str(library)
    target = folder / source.name
    if not target.exists() or json.loads(target.read_text(encoding="utf-8")) != manifest:
        write_json(target, manifest)
    return {str(library): stamp(library)}
