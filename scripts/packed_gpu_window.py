"""Qualify the window and its exact launch, driver, loaded image and screenshots."""

from dataclasses import dataclass
import hashlib
from pathlib import Path
import re

from packed_gpu_assets import read_json, require
from packed_gpu_receipt import check_runtime, check_stage, check_startup, provider_for


@dataclass(frozen=True)
class WindowProfile:
    rid: str
    kind: str
    driver_id: int | None = None
    driver_name: str | None = None


PROFILES = {
    "linux-x64-x11": WindowProfile("linux-x64", "X11", 13, "llvmpipe"),
    "linux-x64-wayland": WindowProfile("linux-x64", "Wayland", 13, "llvmpipe"),
    "linux-arm64-x11": WindowProfile("linux-arm64", "X11", 13, "llvmpipe"),
    "linux-arm64-wayland": WindowProfile("linux-arm64", "Wayland", 13, "llvmpipe"),
    "win32-lavapipe": WindowProfile("win-x64", "Win32", 13, "llvmpipe"),
    "win32-swiftshader": WindowProfile("win-x64", "Win32", 10, "swiftshader"),
    "cocoa": WindowProfile("osx-arm64", "Cocoa"),
}
# Each window host and the KE_WINDOW_PROVIDER value that selects it.
WINDOW_HOSTS = {"silk": "silk", "sdl": "native"}
# The host AppWindow opens when the variable is unset, which is the one Gate 3 qualifies.
STOCK_HOST = "sdl"
VULKAN_SURFACE = 0x01
VULKAN_PLATFORM_SURFACES = {"Win32": 0x02, "X11": 0x04, "Wayland": 0x08}
VULKAN_SYNC_VALIDATION = 0x10
VULKAN_PRESENT_FENCES = (0x10, 0x20)


def read_window_receipt(path, exit_code, log):
    require(path.is_file(), "PLAYER_RECEIPT", scenario=path.stem, exit=exit_code, log=str(log))
    result = read_json(path)
    require(isinstance(result, dict), "RECEIPT_SCHEMA", actual=type(result).__name__)
    return result


def host_suffix(host):
    """Gate 3 reads the plain names, so only the other host carries its name in its files."""
    return "" if host == STOCK_HOST else f"-{host}"


def check_window_host(report, host, provider):
    route = "platform-window" if (host, provider) == ("sdl", "cpp") else "borrowed-handles"
    require(report.get("windowHost") == host, "WINDOW_HOST", expected=host, actual=report.get("windowHost"))
    require(report.get("windowRoute") == route, "WINDOW_ROUTE", expected=route, actual=report.get("windowRoute"))


def check_window_receipt(report, exit_code, profile, session, images, version, abi, native, digest, log, host, *, stock=False):
    started = check_startup(report, exit_code, profile.rid, window=True, stock=stock)
    runtime = check_runtime(report, profile.rid, "jit", version)
    check_stage(started, profile.rid, version, abi, native, digest, window=True)
    window = runtime.get("window") or {}
    require(started.get("windowKind") == profile.kind and window.get("session") == session and report.get("refusal") is None,
            "WINDOW_SESSION", expected_kind=profile.kind, actual_kind=started.get("windowKind"),
            expected=session, actual=window.get("session"))
    check_window_host(window, host, "cpp")
    displayed = "pending-physical-witness" if profile.kind == "Cocoa" else "queue-accepted"
    require(window.get("mode") == "framework-dependent-jit" and window.get("displayedPresentation") == displayed,
            "WINDOW_MODE", expected=displayed, actual=window.get("displayedPresentation"), mode=window.get("mode"))
    require(window.get("deviceClosed") is True and window.get("windowClosed") is True
            and window.get("failure") is None and window.get("closeFailure") is None,
            "WINDOW_CLOSE", device=window.get("deviceClosed"), window=window.get("windowClosed"),
            failure=window.get("failure"), close_failure=window.get("closeFailure"))
    check_window_driver(started, window, runtime.get("windowsVulkan"), profile, images)
    check_window_validation(started.get("validation") or {}, profile, log)

    frames = window.get("frames")
    require(isinstance(frames, list) and len(frames) == 2, "WINDOW_FRAMES", actual=frames)
    before, after = frames
    for frame, phase, extent, vsync, rgba in ((before, "initial", (320, 240), True, "ff0000ff"),
                                             (after, "resized", (480, 360), False, "0000ffff")):
        check_window_frame(frame, profile, phase, extent, vsync, rgba)
    require(after["framebufferWidth"] > before["framebufferWidth"] and after["framebufferHeight"] > before["framebufferHeight"],
            "WINDOW_RESIZE", before=[before["framebufferWidth"], before["framebufferHeight"]],
            after=[after["framebufferWidth"], after["framebufferHeight"]])
    if profile.driver_id is not None:
        require(after["present"]["generation"] > before["present"]["generation"], "WINDOW_RESIZE",
                before=before["present"]["generation"], after=after["present"]["generation"])


def check_window_driver(started, window, windows_vulkan, profile, images):
    _, backend, _, _, _ = provider_for(profile.rid)
    adapter = started.get("adapter") or {}
    require(adapter.get("nativeBackend") == backend and adapter.get("name") and adapter.get("completionFences") is True,
            "ADAPTER_IDENTITY", expected=backend, actual=adapter)
    if profile.driver_id is None:
        require((window.get("metalAppleFamily") or 0) > 0 and (window.get("metalRegistryId") or 0) > 0,
                "ADAPTER_IDENTITY", adapter=adapter["name"], registry_id=window.get("metalRegistryId"))
        return
    vulkan = adapter.get("vulkan") or {}
    presentation = vulkan.get("presentation") or {}
    require(adapter.get("software") is True and profile.driver_name in adapter["name"].lower()
            and vulkan.get("adapterKey", "").startswith("uuid:") and vulkan.get("driver")
            and presentation.get("driverId") == profile.driver_id and presentation.get("driverUuid"),
            "ADAPTER_IDENTITY", expected_driver=profile.driver_id, adapter=adapter)
    check_vulkan_presentation(presentation, profile.kind)
    observed = windows_vulkan if profile.kind == "Win32" else window.get("linuxVulkan")
    require(observed == images, "VULKAN_PROFILE", expected=images, actual=observed)


def check_vulkan_presentation(presentation, kind):
    instance = presentation.get("instanceFeatures")
    surface = VULKAN_SURFACE | VULKAN_PLATFORM_SURFACES[kind]
    surface_mask = VULKAN_SURFACE | sum(VULKAN_PLATFORM_SURFACES.values())
    require(type(instance) is int and instance & surface_mask == surface, "VULKAN_SURFACE",
            kind=kind, expected=surface, actual=instance)
    require(instance & VULKAN_SYNC_VALIDATION, "VULKAN_SYNC_VALIDATION", actual=instance)
    device = presentation.get("deviceFeatures")
    require(type(device) is int and device & sum(VULKAN_PRESENT_FENCES) in VULKAN_PRESENT_FENCES,
            "VULKAN_PRESENT_FENCE", actual=device)


def check_window_validation(validation, profile, log):
    metal = profile.driver_id is None
    require(validation.get("apiRequested") is True and validation.get("apiArmed") is True
            and validation.get("errorCount", -1) == (None if metal else 0)
            and (not metal or validation.get("deviceClass")),
            "VALIDATION_PROFILE", actual=validation)
    if not metal:
        require(validation.get("requestedMode") == validation.get("observedMode") == "Sync", "VALIDATION_MODE")
    else:
        diagnostics = re.findall(r"(?im)^.*(?:\[ERROR\] \[Metal|\-\[MTLDebug|failed assertion|"
                                 r"was aborted due to an error|IOAF code|GPU Hang).*$",
                                 Path(log).read_text(encoding="utf-8", errors="replace"))
        require(not diagnostics, "VALIDATION_ERRORS", log=str(log), diagnostics=diagnostics[:10])


def check_window_frame(frame, profile, phase, extent, vsync, rgba):
    logical = (frame.get("logicalWidth"), frame.get("logicalHeight"))
    width, height = frame.get("framebufferWidth"), frame.get("framebufferHeight")
    require(logical == extent and type(width) is int and type(height) is int
            and 0 < width <= 8192 and 0 < height <= 8192
            and (profile.kind == "Cocoa" or (width, height) == extent),
            "WINDOW_RESIZE", phase=phase, expected=extent, actual=logical, framebuffer=[width, height])
    require(frame.get("requestedVsync") is vsync and frame.get("appliedVsync") is vsync,
            "WINDOW_VSYNC", phase=phase, expected=vsync, actual=frame.get("appliedVsync"))

    pixels = frame.get("screenshot") or {}
    expected_digest = hashlib.sha256(bytes.fromhex(rgba) * width * height).hexdigest()
    require((pixels.get("phase"), pixels.get("width"), pixels.get("height")) == (phase, width, height)
            and pixels.get("vsync") is vsync and pixels.get("uniform") is True and pixels.get("rgba") == rgba
            and pixels.get("digest") == expected_digest,
            "WINDOW_SCREENSHOT", phase=phase, expected=expected_digest, actual=pixels)
    present = frame.get("present") or {}
    if profile.driver_id is not None:
        supported = present.get("supportedModes") or []
        preferred = next((mode for mode in ((3, 2) if vsync else (1, 0, 2)) if mode in supported), None)
        require(2 in supported and present.get("mode") == preferred, "WINDOW_VSYNC", phase=phase,
                expected=preferred, actual=present.get("mode"))
        require(present.get("generation", 0) > 0 and present.get("driverResult") in (0, 1000001003)
                and present.get("attemptsAfter", 0) > present.get("attemptsBefore", -1) >= 0,
                "WINDOW_PRESENT", phase=phase, actual=present)
    else:
        require(not present, "WINDOW_PRESENT", phase=phase, actual=present)
