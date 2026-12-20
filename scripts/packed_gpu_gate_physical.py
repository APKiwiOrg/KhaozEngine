"""Join private owner observations without copying paths or raw diagnostics into the receipt."""

from pathlib import Path
import re
import runpy

from packed_gpu_assets import contained_file, read_json, require, sha256
from packed_gpu_window import PROFILES

WSI_CHECK = runpy.run_path(str(Path(__file__).resolve().parents[1] / "native/probes/window-system/compare_receipts.py"))
COCOA = ("cpp-retina-resize", "cpp-in-flight-close", "managed-retina-resize", "managed-in-flight-close")


def window_pair(profile, expected, managed, cpp):
    kind = PROFILES[profile].kind
    problems = WSI_CHECK["compare"](managed, cpp, profile, kind, kind == "Win32", expected)
    require(not problems, "WINDOW_PAIR")
    return dict(device=cpp["deviceUuid"], driver={key: cpp[key] for key in
                ("driverId", "driverUuid", "driverVersion", "apiVersion", "graphicsQueue", "presentQueue")},
                providers=["managed", "cpp"], compositor=expected["compositor"], session=expected["session"])


def held_drawable(events, candidate, deferred):
    first, dispose, retired, *retry = events
    held = first["drawable"]
    require(first["attempt"] == "admitted-present" and held["held"] == 1 and held["completed"] == 0
            and dispose["attempt"] == "owner-dispose" and dispose["admissionClosed"] is True, "CLOSE_ADMISSION")
    if candidate:
        require(dispose["outcome"] == "CloseInconclusive"
                and dispose["nativeOperation"] == "MTLCommandBuffer.presentCompletion"
                and retired["attempt"] == "retired" and retired["drawable"]["called"] == 1
                and retired["drawable"]["completed"] == 1 and len(retry) == 1
                and retry[0]["attempt"] == "owner-retry" and retry[0]["outcome"] == "definitive"
                and retry[0]["host"]["layerAttached"] == 0, "CLOSE_RETIREMENT")
        observed = [dispose["drawable"], retired["drawable"]]
    else:
        drain = retired["drain"]
        sample = drain["atDrainEnd"]
        require(not retry and dispose["outcome"] == "definitive" and retired["attempt"] == "control-retirement"
                and retired["outcome"] == ("unqualified" if deferred else "qualified")
                and drain["outstanding"] == drain["queueCompleted"] == 1
                and sample["completed"] == sample["drainReleased"] == 1
                and sample["called"] == (0 if deferred else 1), "CONTROL_RETIREMENT")
        observed = [drain, sample]
    require(all(d[key] == held[key] for d in observed for key in ("drawable", "serial")), "DRAWABLE_IDENTITY")


def cocoa(name, receipt, library):
    provider, scenario = name.split("-", 1)
    require(receipt["actualProvider"] == receipt["provider"] == provider and receipt["scenario"] == scenario
            and receipt["loadedNative"] == library, "BINARY_IDENTITY")
    deferred = (name == "managed-in-flight-close" and receipt["passed"] is False
                and receipt["stage"] == "control-retirement" and bool(receipt["error"]))
    require((deferred or (receipt["passed"] is True and receipt["stage"] == "complete" and receipt["error"] is None))
            and receipt["diagnosticCloseError"] is None and receipt["debugDevice"] is True
            and receipt["deviceClass"] == "MTLDebugDevice", "COCOA_RESULT")
    require(re.fullmatch(r"Apple M[0-9]+(?: Pro| Max| Ultra)?", receipt["gpu"])
            and re.fullmatch(r"macOS [0-9.]+", receipt["os"]), "PHYSICAL_HOST")
    resize = scenario == "retina-resize"
    phases = ["first-visible", "resized"] if resize else ["before-close", "after-reopen"]
    if deferred:
        phases.pop()
    settles = receipt["settles"]
    require([s["phase"] for s in settles] == (phases[:1] if resize else phases)
            and all(s["visibilityGateSample"][key] == 1 for s in settles
                    for key in ("occlusionVisible", "windowVisible", "hasScreen", "appActive", "keyWindow")), "VISIBILITY")
    frames = receipt["frames"]
    require([f["phase"] for f in frames][:len(phases)] == phases, "COCOA_PHASES")
    for frame in frames:
        drawable, host = frame["drawable"], frame["host"]
        require(drawable["called"] == 1 and drawable["presentedTime"] > 0
                and drawable["reportedDrawable"] == drawable["drawable"] and host["visible"] == 1
                and frame["framebufferWidth"] == host["layerWidth"] > 0
                and frame["framebufferHeight"] == host["layerHeight"] > 0, "VISIBLE_PRESENT")
    if resize:
        require(frames[0]["host"]["scale"] > 1 and frames[0]["framebufferWidth"] != frames[1]["framebufferWidth"],
                "RETINA_RESIZE")
    else:
        held_drawable(receipt["close"], provider == "cpp", deferred)
    result = dict(platform="osx-arm64", provider=provider, device=receipt["gpu"], driver=receipt["os"],
                  tier="physical API debug", outcome="unqualified" if deferred else "passed")
    if deferred:
        result["gap"] = "Managed drain completed before the presented handler. Retirement remains unqualified."
    if resize and receipt["backingTransition"] == "no-display-with-a-different-backing-scale":
        result["gap"] = "No second display at a different backing scale."
    return result


VULKAN_HOSTS = {"Win32": ("win-x64",), "X11": ("linux-x64", "linux-arm64"), "Wayland": ("linux-x64", "linux-arm64")}
VULKAN_OBSERVATIONS = {f"{provider}-{rid}-{kind}": (provider, rid, kind) for provider in ("cpp", "managed")
                       for kind, rids in VULKAN_HOSTS.items() for rid in rids}


def physical_vulkan(name, receipt, libraries):
    provider, rid, kind = VULKAN_OBSERVATIONS[name]
    require(receipt["loadedNative"] == libraries[rid] and receipt["abi"] == libraries[rid]["abi"],
            "BINARY_IDENTITY")
    require(receipt["provider"] == receipt["actualProvider"] == provider and receipt["pinned"] is True
            and receipt["windowKind"] == kind and receipt["closed"] is True and not receipt["frames"]
            and all(receipt[key] is None for key in ("error", "deviceLoss", "cleanupError"))
            and receipt["validation"] == dict(mode="Sync", layer=WSI_CHECK["LAYER"], closed=True, errors=0)
            and not list(WSI_CHECK["check_features"](receipt, kind))
            and all(WSI_CHECK["digest"](receipt[key], 32) for key in ("deviceUuid", "driverUuid"))
            and receipt["driverId"] not in (10, 13) and receipt["driverVersion"] > 0, "PHYSICAL_WSI")
    return dict(platform=rid, provider=provider, outcome="passed", tier="physical sync", device=None, driver=None,
                gap="Private hardware identifiers withheld. Manual DPI and monitor changes are separate observations.")


class Physical:
    def __init__(self, index):
        self.index = index

    def join(self, identity):
        data = read_json(self.index) if self.index else {}
        pending = set(COCOA)
        entries = data.get("observations", {})
        require(set(entries) <= pending | VULKAN_OBSERVATIONS.keys(), "UNKNOWN_OBSERVATION")
        pending.update(entries)
        results = {}
        for name in sorted(pending):
            try:
                require(name in entries, "MISSING")
                require(data.get("source") == identity["source"] and data.get("package") == identity["package"],
                        "TREE_OR_PACKAGE")
                entry = entries[name]
                path = contained_file(self.index.parent, entry["file"])
                digest = sha256(path)
                require(digest == entry["sha256"], "RECEIPT_DIGEST")
                receipt = read_json(path)
                if name in COCOA:
                    result = cocoa(name, receipt, identity["libraries"]["osx-arm64"])
                else:
                    result = physical_vulkan(name, receipt, identity["libraries"])
                results[name] = dict(result, receipt_sha256=digest)
            except (KeyError, ValueError, TypeError, OSError, IndexError, AttributeError) as error:
                reason = getattr(error, "reason", "INVALID_RECEIPT")
                results[name] = dict(outcome="refused", gap=f"REPEAT {name} ({reason})")
        return results
