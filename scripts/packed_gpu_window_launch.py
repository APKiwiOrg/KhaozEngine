"""Collect the requested window session and installed ICD before starting the player."""

import os
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import subprocess
import sysconfig
from uuid import uuid4

from packed_gpu_assets import read_json, require, sha256


def session_id():
    if os.name != "nt":
        return os.getsid(0)
    import ctypes
    from ctypes import wintypes

    process_to_session = ctypes.WinDLL("kernel32", use_last_error=True).ProcessIdToSessionId
    process_to_session.argtypes = (wintypes.DWORD, ctypes.POINTER(wintypes.DWORD))
    process_to_session.restype = wintypes.BOOL
    result = wintypes.DWORD()
    if not process_to_session(os.getpid(), ctypes.byref(result)):
        raise ctypes.WinError(ctypes.get_last_error())
    return result.value


def image_record(path):
    image = path.resolve(strict=True)
    return {"path": str(image), "sha256": sha256(image)}


def library_form(library, windows=os.name == "nt"):
    """Classify a manifest library_path as the Vulkan loader does on Windows or POSIX."""
    if (PureWindowsPath if windows else PurePosixPath)(library).is_absolute():
        return "absolute"
    # The loader joins any path with a separator to the manifest folder, ".\\x.dll" included, and gives a bare
    # file name to the system library search. pathlib drops a leading ".", so test the raw string.
    # https://github.com/KhronosGroup/Vulkan-Loader/blob/main/docs/LoaderDriverInterface.md#driver-manifest-file-format
    separators = ("\\", "/") if windows else ("/",)
    return "relative" if any(separator in library for separator in separators) else "bare"


def manifest_image(path, section, env=None):
    require(path.is_file(), "VULKAN_PROFILE", manifest=str(path))
    library = read_json(path)[section]["library_path"]
    form = library_form(library)
    if form == "absolute":
        return image_record(Path(library))
    if form == "relative":
        return image_record(path.parent / library)
    return image_record(system_library(library, os.environ if env is None else env, path))


def system_library(name, env, manifest):
    multiarch = sysconfig.get_config_var("MULTIARCH")
    roots = [Path(root, multiarch) for root in ("/lib", "/usr/lib") if multiarch] + [Path("/lib"), Path("/usr/lib")]
    searched = [Path(directory) for directory in env.get("LD_LIBRARY_PATH", "").split(os.pathsep) if directory]
    candidates = [directory / name for directory in searched] + linker_cache(name) + [root / name for root in roots]
    found = next((candidate for candidate in candidates if candidate.is_file()), None)
    require(found is not None, "VULKAN_PROFILE", manifest=str(manifest), library=name)
    return found


def linker_cache(name):
    try:
        listing = subprocess.run(["ldconfig", "-p"], capture_output=True, text=True, check=True).stdout
    except (OSError, subprocess.CalledProcessError):
        return []
    return [Path(line.split(" => ", 1)[1].strip()) for line in listing.splitlines()
            if " => " in line and line.split()[0] == name]


def window_launch_env(profile, env, upstream):
    launch = uuid4().hex
    env.update(KE_WINDOW_PROVIDER="silk", KE_PACKED_WINDOW_LAUNCH=launch)
    expected = dict(launch=launch, sessionId=session_id(), sessionType=None, display=None,
                    waylandDisplay=None, waylandRuntime=None, waylandSocket=None, icdManifest=None)
    if profile.kind == "Cocoa":
        env.update(KE_METAL_VALIDATION="on", MTL_DEBUG_LAYER="1")
        return expected, {}

    env.update(KE_VULKAN_VALIDATION="sync", KE_VULKAN_PIPELINE_CACHE="off", KE_VULKAN_SPIRV_CACHE="off")
    env.pop("KE_VULKAN_DEVICE", None)
    if profile.kind == "Win32":
        variable = "KE_WSI_SWIFTSHADER_ICD" if profile.driver_id == 10 else "KE_WSI_LAVAPIPE_ICD"
        manifest = Path(upstream[variable]).resolve(strict=True)
        layer = Path(upstream["KE_WSI_VALIDATION_MANIFEST"])
        loader = Path(upstream["SYSTEMROOT"]) / "System32/vulkan-1.dll"
        driver = manifest_image(manifest, "ICD")
        env.pop("VK_DRIVER_FILES", None)
        env.pop("VK_LAYER_PATH", None)
        env.update(VK_LOADER_DEBUG="all", KE_PACKED_WINDOW_ICD=str(manifest), KE_PACKED_WINDOW_DRIVER=driver["path"])
    else:
        configure_linux_session(profile, env, upstream, expected)
        manifest = Path(upstream["VK_DRIVER_FILES"]).resolve(strict=True)
        layer = Path(upstream["VK_LAYER_PATH"]) / "VkLayer_khronos_validation.json"
        loader = Path(upstream["KE_WSI_VULKAN_LOADER"])
        driver = manifest_image(manifest, "ICD")
        env.update(VK_DRIVER_FILES=str(manifest), VK_LAYER_PATH=str(layer.parent))
    expected["icdManifest"] = str(manifest)
    return expected, {"loader": image_record(loader), "driver": driver, "validation": manifest_image(layer, "layer")}


def configure_linux_session(profile, env, upstream, expected):
    kind = profile.kind.lower()
    require(upstream.get("XDG_SESSION_TYPE") == kind, "WINDOW_SESSION", expected=kind, actual=upstream.get("XDG_SESSION_TYPE"))
    env["XDG_SESSION_TYPE"] = expected["sessionType"] = kind
    if kind == "x11":
        display = upstream.get("DISPLAY", "")
        auth = upstream.get("XAUTHORITY")
        require(re.fullmatch(r":\d+(\.\d+)?", display) and auth and Path(auth).is_file()
                and not upstream.get("WAYLAND_DISPLAY"), "WINDOW_SESSION", expected=kind, actual=display)
        env.update(DISPLAY=display, XAUTHORITY=auth)
        expected["display"] = display
    else:
        display = upstream.get("WAYLAND_DISPLAY")
        runtime = upstream.get("XDG_RUNTIME_DIR")
        require(display and runtime and (Path(runtime) / display).is_socket() and not upstream.get("DISPLAY"),
                "WINDOW_SESSION", expected=kind, actual=display)
        env.update(WAYLAND_DISPLAY=display, XDG_RUNTIME_DIR=runtime)
        expected.update(waylandDisplay=display, waylandRuntime=runtime, waylandSocket=str(Path(runtime) / display))
