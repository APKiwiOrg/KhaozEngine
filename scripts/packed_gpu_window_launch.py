"""Collect the requested window session and installed ICD before starting the player."""

import os
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
from uuid import uuid4

from packed_gpu_assets import CellRefusal, read_json, require, sha256
from packed_gpu_window import WINDOW_HOSTS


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


def library_form(library, windows=os.name == "nt", *, manifest=None):
    """Accept only manifest paths whose library identity is independent of system search."""
    identifiers = dict(manifest=str(manifest) if manifest is not None else None, library=library)
    require(isinstance(library, str) and "\0" not in library, "VULKAN_PROFILE", **identifiers)
    # The Windows loader tests raw backslashes. pathlib normalizes mixed UNC prefixes and strips a leading dot.
    # https://github.com/KhronosGroup/Vulkan-Loader/blob/v1.4.363/loader/loader.c#L2473-L2521
    require(not (windows and library.startswith("/") and "\\" in library), "VULKAN_PROFILE", **identifiers)
    path = (PureWindowsPath if windows else PurePosixPath)(library)
    if path.is_absolute() and not path.drive.startswith(("\\\\?\\", "\\\\.\\")):
        return "absolute"
    separator = "\\" if windows else "/"
    require(not path.anchor and separator in library, "VULKAN_PROFILE", **identifiers)
    return "relative"


def manifest_image(path, section):
    require(path.is_file(), "VULKAN_PROFILE", manifest=str(path), library=None)
    library = None
    try:
        library = read_json(path)[section]["library_path"]
        form = library_form(library, manifest=path)
        return image_record(Path(library) if form == "absolute" else path.parent / library)
    except CellRefusal:
        raise
    except (OSError, ValueError, KeyError, TypeError) as error:
        raise CellRefusal("VULKAN_PROFILE", manifest=str(path), library=library) from error


def window_launch_env(profile, env, upstream, host):
    """Host None leaves the window host to the engine."""
    launch = uuid4().hex
    env["KE_PACKED_WINDOW_LAUNCH"] = launch
    if host is not None:
        env["KE_WINDOW_PROVIDER"] = WINDOW_HOSTS[host]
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
        loader = Path(env["SYSTEMROOT"]) / "System32/vulkan-1.dll"
        driver = manifest_image(manifest, "ICD")
        env.pop("VK_DRIVER_FILES", None)
        env.pop("VK_LAYER_PATH", None)
        env.update(VK_LOADER_DEBUG="all", KE_PACKED_WINDOW_ICD=str(manifest), KE_PACKED_WINDOW_DRIVER=driver["path"])
    else:
        configure_linux_session(profile, env, upstream, expected)
        for key in ("VK_DRIVER_FILES", "VK_LAYER_PATH"):
            if key not in env:
                env[key] = upstream[key]
            env[key] = str(Path(env[key]).resolve(strict=True))
        manifest = Path(env["VK_DRIVER_FILES"])
        layer = Path(env["VK_LAYER_PATH"]) / "VkLayer_khronos_validation.json"
        loader = Path(upstream["KE_WSI_VULKAN_LOADER"])
        driver = manifest_image(manifest, "ICD")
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
