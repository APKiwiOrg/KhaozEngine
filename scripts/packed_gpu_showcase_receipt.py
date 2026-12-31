"""Acceptance rules for the packaged Showcase and the later owner-run Windows check."""

from contextlib import contextmanager
import ctypes
import hashlib
from pathlib import Path, PureWindowsPath
import re
import struct
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import zlib

from packed_gpu_assets import LIBRARIES, check_hash, contained_file, read_json, require
from native_host_stage import host_rid
from packed_gpu_receipt import check_stage, check_startup
import packed_gpu_window
from packed_gpu_window import PROFILES, WINDOW_HOSTS, check_window_driver, check_window_host, check_window_validation, host_suffix

RID = "win-x64"
PROFILE = PROFILES["win32-lavapipe"]
SIZES = [(1280, 720), (1600, 900), (1024, 640)]
MODES = ["BorderlessFullscreen", "ExclusiveFullscreen", "Windowed"]
# The window device feature bit of each route that retires presented images.
COMPLETIONS = {0x10: "KhrFence", 0x20: "ExtFence", 0x40: "QueueIdle"}
STEPS = ["world", "resize", "maximize", "restore", "F10", "F10", "F10", "F7", "F7", "F9", "F9", "F9"]


def evidence_file(evidence, stem, host, extension="json", renderer=None):
    suffix = host_suffix(host) + ("" if renderer is None else f"-{renderer}")
    return evidence / f"{stem}{suffix}.{extension}"


def launches():
    """Each window host with the default renderer, and the stock host again with the managed renderer."""
    return [(host, None) for host in WINDOW_HOSTS] + [(packed_gpu_window.STOCK_HOST, "managed")]


def digest(value):
    return isinstance(value, str) and re.fullmatch("[a-f0-9]{64}", value)


def check_device(startup, hosted, images, expected):
    started = check_startup(startup, 0, RID, window=True, stock=True)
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
            and present.get("instanceFeatures", 0) & 15 == 3, "PRESENT_SUPPORT", presentation=present)
    completion = COMPLETIONS.get(present.get("deviceFeatures", 0) & sum(COMPLETIONS))
    require(completion is not None and present.get("completion") == completion, "PRESENT_COMPLETION",
            expected=completion, presentation=present)
    validation = started.get("validation") or {}
    if hosted:
        check_window_driver(started, {}, images, PROFILE, expected)
        check_window_validation(validation, PROFILE, None)
    else:
        require(present["driverId"] not in (10, 13) and validation.get("errorCount") == 0
                and validation.get("apiArmed") is validation.get("apiRequested"), "HARDWARE_PROFILE")
        require(re.fullmatch(r"VkPhysicalDeviceProperties\.driverVersion=[1-9][0-9]*", vulkan["driver"]), "DRIVER_VERSION",
                driver=vulkan["driver"])
        loader = images.get("loader") or {}
        path = PureWindowsPath(loader.get("path", ""))
        require(path.is_absolute() and path.parent.name.lower() == "system32"
                and path.name.lower() == "vulkan-1.dll" and digest(loader.get("sha256")), "VULKAN_LOADER")
    return started


def decode_png(path, data, width, height):
    """Decode the unfiltered RGBA8 output of KhaozEngine.Imaging.PngWriter independently."""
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
    return rgba


class ImageInfo(ctypes.Structure):
    _fields_ = [(key, ctypes.c_uint32) for key in ("size", "version", "reason", "width", "height")] + [
        (key, ctypes.c_uint64) for key in ("rgba_bytes", "native_peak_bytes", "combined_peak_bytes", "required_peak_bytes")]


class ImageLimits(ctypes.Structure):
    _fields_ = [(key, ctypes.c_uint32) for key in ("size", "version", "admission", "expected_width", "expected_height")] + [
        ("max_pixels", ctypes.c_uint64), ("max_peak_bytes", ctypes.c_uint64)]


def decode_jpeg(path, data, width, height, native):
    """Use a verified library's khaoz_image_visual_decode export with caller-bounded image limits."""
    require(data.startswith(b"\xff\xd8") and data.endswith(b"\xff\xd9"), "CAPTURE_FORMAT", file=path.name)
    require(native is not None, "CAPTURE_DECODER", file=path.name)
    try:
        decode = ctypes.CDLL(str(native)).khaoz_image_visual_decode
    except (OSError, AttributeError):
        require(False, "CAPTURE_DECODER", file=path.name, library=str(native))
    decode.argtypes = [ctypes.c_char_p, ctypes.c_uint64, ctypes.POINTER(ImageLimits),
                       ctypes.c_void_p, ctypes.c_uint64, ctypes.POINTER(ImageInfo)]
    decode.restype = ctypes.c_int32
    limits = ImageLimits(ctypes.sizeof(ImageLimits), 1, 1, width, height, width * height, 256 * 1024 * 1024)
    info = ImageInfo(ctypes.sizeof(ImageInfo), 1)
    output = ctypes.create_string_buffer(width * height * 4)
    status = decode(data, len(data), ctypes.byref(limits), output, len(output), ctypes.byref(info))
    require(status == 0 and (info.width, info.height, info.rgba_bytes) == (width, height, len(output)),
            "CAPTURE_FORMAT", file=path.name, status=status, reason_code=info.reason)
    return output.raw


def check_capture(path, image, native):
    width, height = image["width"], image["height"]
    require(type(width) is int and type(height) is int and 0 < min(width, height) and max(width, height) <= 2560,
            "CAPTURE_DIMENSIONS", file=path.name)
    data = path.read_bytes()
    require(hashlib.sha256(data).hexdigest() == image["sha256"], "CAPTURE_HASH", file=path.name)
    if path.suffix == ".png":
        rgba = decode_png(path, data, width, height)
    else:
        require(path.suffix == ".jpg", "CAPTURE_FORMAT", file=path.name)
        rgba = decode_jpeg(path, data, width, height, native)
    colors = {rgba[i:i + 3] for y in range(height // 4, 3 * height // 4, 4)
              for x in range(width // 4, 3 * width // 4, 4) for i in [(y * width + x) * 4]}
    require(len(colors) >= 16 and len(colors) == image["sceneColors"] and hashlib.sha256(rgba).hexdigest() == image["rgbaSha256"],
            "CAPTURE_PIXELS", file=path.name)


def check_presentation(report, hosted):
    require(report.get("cleanClose") is True and report.get("errors") == [], "WINDOW_CLOSE")
    require(report.get("roomEntered") is True and report.get("worldFrames", 0) > 0
            and report.get("menuSeen") is (not hosted), "MISSING_ROOM")
    require(report.get("ownerVerdict") == ("pending" if hosted else "pass"), "OWNER_VERDICT")
    rows = report.get("captures") or []
    require(len(rows) == (1 if hosted else len(STEPS)), "MISSING_CAPTURE", count=len(rows))
    previous = 0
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
        require(size == (width, height) == (observed.get("swapchainWidth"), observed.get("swapchainHeight")),
                "SWAPCHAIN_EXTENT", index=index)
        if mode == "BorderlessFullscreen":
            monitor = request.get("monitor") or {}
            require(observed.get("state") == "Normal" and observed.get("border") == "Hidden"
                    and all(type(monitor.get(key)) is int and monitor[key] == observed.get(key)
                            for key in ("x", "y", "width", "height")), "BORDERLESS_MONITOR", index=index)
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
        require((image["width"], image["height"]) == (fit(width), fit(height)), "CAPTURE_CONTENT", index=index)
        require(PureWindowsPath(image["file"]).name == image["file"] and digest(image["sha256"])
                and digest(image["rgbaSha256"]) and image["sceneColors"] >= 16, "CAPTURE_CONTENT", index=index)


def check_activity(report, directory, hosted, native=None):
    check_presentation(report, hosted)
    files = set()
    names = {entry.name for entry in directory.iterdir()}
    for index, row in enumerate(report["captures"]):
        image = row["image"]
        name = image["file"]
        require(name in names and PureWindowsPath(name).name == name, "CAPTURE_PATH", index=index, file=name)
        path = contained_file(directory, name)
        stat = path.stat()
        identity = (stat.st_dev, stat.st_ino)
        require(identity not in files, "CAPTURE_PATH", index=index, file=name)
        files.add(identity)
        check_capture(path, image, native)


def check_environment(report, requested, hosted, renderer=None):
    """A hardware run holds no engine variable but the one that names its window host."""
    variables = report.get("environment")
    require(isinstance(variables, dict), "PLAYER_ENVIRONMENT", actual=variables)
    expected = {} if requested is None else {"KE_WINDOW_PROVIDER": WINDOW_HOSTS[requested]}
    if renderer is not None:
        expected["KE_RENDERER"] = renderer
    actual = {name.upper(): value for name, value in variables.items()
              if name.upper() in ("KE_GRAPHICS_BACKEND", "KE_WINDOW_PROVIDER", "KE_RENDERER")
              or not hosted and name.upper().startswith("KE_")}
    require(actual == expected, "PLAYER_ENVIRONMENT", expected=expected, actual=actual)


def check_renderer(report, renderer):
    """The receipt names the renderer that recorded each room frame, as the scene itself reports it."""
    drew = report.get("renderers")
    expected = ["Managed"] if renderer == "managed" else ["Native"]
    require(drew == expected, "RENDERER", requested=renderer, actual=drew)


def check_bundle(receipt, player, player_hash, *, requested, hosted, images, launch, renderer=None):
    """`requested` and `renderer` are the window host and KE_RENDERER the run set, None where it set neither."""
    check_hash(player / "player.json", player_hash, "PLAYER_MANIFEST")
    expected = read_json(player / "player.json")
    report = read_json(receipt)
    require(report.get("schema") == 1 and report.get("profile") == ("hosted-lavapipe" if hosted else "hardware")
            and (not hosted or report.get("launch") == launch) and report.get("rid") == RID
            and report.get("runtime", "").startswith(".NET 10.") and report.get("windowsBuild")
            and report.get("playerSha256") == player_hash and report.get("bundle") == expected, "PLAYER_IDENTITY")
    check_window_host(report, requested or packed_gpu_window.STOCK_HOST, "cpp")
    check_environment(report, requested, hosted, renderer)
    check_renderer(report, renderer)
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
    require(expected["native"] in expected["files"], "NATIVE_PATH", path=expected["native"])
    return report


@contextmanager
def image_decoder(player, bundle):
    """The player's own library on Windows, elsewhere this machine's library from the player's Native package."""
    rid = host_rid()
    if rid == RID:
        yield contained_file(player, bundle["native"])
        return
    require(rid in LIBRARIES, "CAPTURE_DECODER", rid=rid)
    with TemporaryDirectory(prefix="showcase-decoder-") as directory, ZipFile(player / bundle["nativePackage"]) as package:
        member = f"runtimes/{rid}/native/{LIBRARIES[rid]}"
        require(member in package.namelist(), "CAPTURE_DECODER", rid=rid, member=member)
        library = Path(directory).resolve() / LIBRARIES[rid]
        library.write_bytes(package.read(member))
        yield library


def check_receipt(receipt, player, player_hash, *, requested=None, hosted=False, images=None, launch=None,
                  renderer=None):
    report = check_bundle(receipt, player, player_hash, requested=requested, hosted=hosted, images=images, launch=launch,
                          renderer=renderer)
    with image_decoder(player, report["bundle"]) as native:
        check_activity(report, receipt.parent, hosted, native)
    return report
