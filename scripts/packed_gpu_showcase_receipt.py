"""Acceptance rules for the packaged Showcase and the later owner-run Windows check."""

import hashlib
from pathlib import Path, PureWindowsPath
import re
import struct
import zlib

from packed_gpu_assets import check_hash, contained_file, read_json, require
from packed_gpu_receipt import check_stage, check_startup
from packed_gpu_window import PROFILES, check_window_driver, check_window_validation

RID = "win-x64"
PROFILE = PROFILES["win32-lavapipe"]
SIZES = [(1280, 720), (1600, 900), (1024, 640)]
MODES = ["BorderlessFullscreen", "ExclusiveFullscreen", "Windowed"]
STEPS = ["world", "resize", "maximize", "restore", "F10", "F10", "F10", "F7", "F7", "F9", "F9", "F9"]


def digest(value):
    return isinstance(value, str) and re.fullmatch("[a-f0-9]{64}", value)


def check_device(startup, hosted, images, expected):
    started = check_startup(startup, 0, RID, window=True)
    require(startup.get("runtimeMode") == "JIT" and startup.get("refusal") is None
            and started.get("windowKind") == "Win32", "STARTUP_PROFILE")
    adapter = started.get("adapter") or {}
    vulkan = adapter.get("vulkan") or {}
    present = vulkan.get("presentation") or {}
    require(adapter.get("software") is hosted, "SOFTWARE_ADAPTER", hosted=hosted, adapter=adapter.get("name"))
    require(adapter.get("nativeBackend") == "VulkanNative" and adapter.get("compute") is True
            and adapter.get("completionFences") is True and adapter.get("maxColorAttachments", 0) > 0
            and adapter.get("maxRenderTexture2DDimension", 0) >= 1024
            and present.get("apiVersion", 0) >= 4206592, "FEATURE_FLOOR", adapter=adapter)
    require(vulkan.get("adapterKey", "").startswith("uuid:") and vulkan.get("driver") and adapter.get("name")
            and present.get("driverUuid") and present.get("driverId")
            and all(type(present.get(key)) is int and 0 <= present[key] < 0xffffffff
                    for key in ("graphicsQueue", "presentQueue"))
            and present.get("instanceFeatures", 0) & 15 == 3 and present.get("deviceFeatures", 0) & 48 in (16, 32),
            "PRESENT_SUPPORT", presentation=present)
    validation = started.get("validation") or {}
    if hosted:
        check_window_driver(started, {}, images, PROFILE, expected)
        check_window_validation(validation, PROFILE, None)
    else:
        require(present["driverId"] not in (10, 13) and validation.get("errorCount") == 0
                and validation.get("apiArmed") is validation.get("apiRequested"), "HARDWARE_PROFILE")
        loader = images.get("loader") or {}
        path = PureWindowsPath(loader.get("path", ""))
        require(path.is_absolute() and path.parent.name.lower() == "system32"
                and path.name.lower() == "vulkan-1.dll" and digest(loader.get("sha256")), "VULKAN_LOADER")
    return started


def check_hosted_png(path, image):
    """Decode the unfiltered RGBA8 output of KhaozEngine.Imaging.PngWriter independently."""
    data = path.read_bytes()
    width, height = image["width"], image["height"]
    header = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    require(data.startswith(b"\x89PNG\r\n\x1a\n") and len(data) >= 57 and max(width, height) <= 2560,
            "CAPTURE_FORMAT", file=path.name)
    offset = 8
    for kind in (b"IHDR", b"IDAT", b"IEND"):
        require(offset + 12 <= len(data), "CAPTURE_FORMAT", file=path.name)
        length, actual = struct.unpack_from(">I4s", data, offset)
        end = offset + 8 + length
        require(actual == kind and end + 4 <= len(data)
                and struct.unpack_from(">I", data, end)[0] == zlib.crc32(data[offset + 4:end]),
                "CAPTURE_FORMAT", file=path.name)
        body = data[offset + 8:end]
        if kind == b"IHDR":
            require(body == header, "CAPTURE_DIMENSIONS", file=path.name)
        elif kind == b"IDAT":
            decoder = zlib.decompressobj()
            stride = width * 4 + 1
            try:
                raw = decoder.decompress(body, stride * height + 1)
            except zlib.error:
                require(False, "CAPTURE_FORMAT", file=path.name)
            require(decoder.eof and not decoder.unused_data and len(raw) == stride * height and not any(raw[::stride]),
                    "CAPTURE_FORMAT", file=path.name)
            rgba = b"".join(raw[i + 1:i + stride] for i in range(0, len(raw), stride))
        offset = end + 4
    require(offset == len(data) and not body, "CAPTURE_FORMAT", file=path.name)
    colors = {rgba[i:i + 3] for y in range(height // 4, 3 * height // 4, 4)
              for x in range(width // 4, 3 * width // 4, 4) for i in [(y * width + x) * 4]}
    require(len(colors) == image["sceneColors"] and hashlib.sha256(rgba).hexdigest() == image["rgbaSha256"],
            "CAPTURE_PIXELS", file=path.name)


def check_activity(report, directory, hosted):
    require(report.get("cleanClose") is True and report.get("errors") == [], "WINDOW_CLOSE")
    require(report.get("roomEntered") is True and report.get("worldFrames", 0) > 0
            and report.get("menuSeen") is (not hosted), "MISSING_ROOM")
    require(report.get("ownerVerdict") == ("pending" if hosted else "pass"), "OWNER_VERDICT")
    rows = report.get("captures") or []
    require(len(rows) == (1 if hosted else len(STEPS)), "MISSING_CAPTURE", count=len(rows))
    previous = 0
    files = set()
    for index, row in enumerate(rows):
        request, observed = row["request"], row["observed"]
        action = STEPS[index]
        frame = row.get("worldFrame", 0)
        require(previous < frame <= report["worldFrames"], "WORLD_FRAME", index=index)
        previous = frame
        mode = MODES[index - 9] if index >= 9 else "Windowed"
        vsync = index != 7
        size = observed["width"], observed["height"]
        width, height = observed["framebufferWidth"], observed["framebufferHeight"]
        require(request["action"] == action and request["mode"] == observed["mode"] == mode
                and request["vsync"] is observed["vsync"] is observed["appliedVsync"] is vsync
                and observed["maximized"] is (index == 2) and min(*size, width, height,
                    observed["logicalWidth"], observed["logicalHeight"]) > 0
                and size == (request["width"], request["height"]), "DISPLAY_TRANSITION", index=index)
        if index in (1, 2, 3):
            prior = rows[index - 1]["observed"]
            pixels = (width, height)
            require(pixels != (prior["framebufferWidth"], prior["framebufferHeight"]), "WINDOW_RESIZE", index=index)
            if index == 2:
                require(width >= prior["framebufferWidth"] and height >= prior["framebufferHeight"], "MAXIMIZE")
            if index == 3:
                resized = rows[1]["observed"]
                require(size == (resized["width"], resized["height"])
                        and pixels == (resized["framebufferWidth"], resized["framebufferHeight"]), "RESTORE")
        if 4 <= index <= 6:
            require(size == SIZES[index - 4], "WINDOW_SIZE", actual=size)
        if index in (7, 8, 11):
            require(size == SIZES[-1], "RESTORE", actual=size)
        supported = observed["supportedModes"]
        preferred = next((m for m in ((3, 2) if vsync else (1, 0, 2)) if m in supported), None)
        require(2 in supported and observed["presentMode"] == preferred and observed["generation"] > 0
                and observed["attemptsAfter"] > observed["attemptsBefore"] >= 0
                and observed["driverResult"] in (0, 1000001003), "WINDOW_PRESENT", index=index)
        image = row["image"]
        longest = max(width, height)
        fit = lambda side: side if longest <= 2560 else max(1, (side * 2560 + longest // 2) // longest)
        require((image["width"], image["height"]) == (fit(width), fit(height)) and image["sceneColors"] >= 16
                and digest(image["rgbaSha256"]) and image["file"] not in files, "CAPTURE_CONTENT", index=index)
        path = contained_file(directory, image["file"])
        check_hash(path, image["sha256"], "CAPTURE_HASH")
        if hosted:
            check_hosted_png(path, image)
        files.add(image["file"])


def check_receipt(receipt, player, player_hash, *, hosted=False, images=None, launch=None):
    check_hash(player / "player.json", player_hash, "PLAYER_MANIFEST")
    expected = read_json(player / "player.json")
    report = read_json(receipt)
    require(report.get("schema") == 1 and report.get("profile") == ("hosted-lavapipe" if hosted else "hardware")
            and (not hosted or report.get("launch") == launch) and report.get("rid") == RID
            and report.get("runtime", "").startswith(".NET 10.") and report.get("windowsBuild")
            and report.get("playerSha256") == player_hash and report.get("bundle") == expected, "PLAYER_IDENTITY")
    require(report.get("loaded") == expected["managed"], "MANAGED_LOAD_IDENTITY")
    require(report.get("runtimeModules") == {name: expected["files"][name] for name in ("coreclr.dll", "clrjit.dll")},
            "RUNTIME_LOAD_IDENTITY")
    check_hash(player / "manifest.json", expected["manifestSha256"], "FEED_MANIFEST_HASH")
    manifest = read_json(player / "manifest.json")
    check_hash(player / "inventory.json", manifest["inventory_sha256"], "INVENTORY_HASH")
    check_hash(player / expected["nativePackage"], expected["packageSha256"], "PACKAGE_HASH")
    for name, value in expected["files"].items():
        check_hash(contained_file(player, name), value, "RUNTIME_HASH")
    started = check_device(report["startup"], hosted, report["windowsVulkan"], images)
    exe = PureWindowsPath(report["playerPath"])
    require(exe.is_absolute() and exe.name == "KhaozEngine.Showcase.exe", "PLAYER_PATH", path=str(exe))
    image = exe.parent / expected["native"]
    check_stage(started, RID, expected["version"], expected["abi"], Path(str(image)),
                expected["files"][expected["native"]], window=True)
    check_activity(report, receipt.parent, hosted)
    return report
