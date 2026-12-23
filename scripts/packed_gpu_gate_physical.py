"""Join private owner observations without copying paths or raw diagnostics into the receipt."""

import hashlib
import math
from pathlib import Path
import re
import runpy

from packed_gpu_assets import contained_file, read_json, require, sha256
import packed_gpu_window
from packed_gpu_window import PROFILES, check_window_host

WSI_CHECK = runpy.run_path(str(Path(__file__).resolve().parents[1] / "native/probes/window-system/compare_receipts.py"))
COCOA = ("cpp-retina-resize", "cpp-in-flight-close", "managed-retina-resize", "managed-in-flight-close")
COCOA_ASSEMBLIES = {"MetalWindowSmoke", "KhaozEngine.Gpu", "KhaozEngine.Gpu.Metal", "KhaozEngine.Native", "KhaozEngine.Windowing"}
INVALID = (KeyError, ValueError, TypeError, OSError, IndexError, AttributeError)


def window_pair(profile, expected, managed, cpp):
    kind = PROFILES[profile].kind
    problems = WSI_CHECK["compare"](managed, cpp, profile, kind, kind == "Win32", expected, packed_gpu_window.STOCK_HOST)
    require(not problems, "WINDOW_PAIR")
    return dict(device=cpp["deviceUuid"], driver={key: cpp[key] for key in
                ("driverId", "driverUuid", "driverVersion", "apiVersion", "graphicsQueue", "presentQueue")},
                providers=["managed", "cpp"], compositor=expected["compositor"], session=expected["session"])


def live(host):
    return host["viewLive"] == host["layerAttached"] == 1 and host["closeStarted"] == 0


def check_callback(drawable, *, held):
    counters = ("held", "alive", "completed", "drainReleased", "called", "handlerOnMainThread")
    require(all(type(drawable.get(k)) is int and drawable[k] in (0, 1) for k in counters)
            and drawable["held"] == int(held)
            and (held or drawable["completed"] == drawable["drainReleased"] == 0), "COCOA_CALLBACK")
    require(all(type(drawable.get(k)) is int and drawable[k] >= 0 for k in ("drawable", "reportedDrawable", "serial"))
            and drawable["serial"] > 0, "DRAWABLE_IDENTITY")
    handler = drawable.get("atHandler")
    fields = ("occlusionState", "sampledAt", "sampled", "occlusionVisible", "hasScreen",
              "displayId", "appActive", "keyWindow", "windowVisible")
    require(isinstance(handler, dict) and all(type(handler.get(k)) in (int, float) for k in fields), "COCOA_CALLBACK")
    observed, presented = drawable.get("handlerObservedAt"), drawable.get("presentedTime")
    require(all(type(t) in (int, float) and math.isfinite(t) and t >= 0 for t in (observed, presented)),
            "COCOA_CALLBACK")
    if drawable["called"]:
        require(drawable["reportedDrawable"] == drawable["drawable"] and handler["sampled"] == 1
                and 0 < handler["sampledAt"] <= observed, "COCOA_CALLBACK")
    else:
        require(drawable["reportedDrawable"] == observed == presented == drawable["handlerOnMainThread"] == 0
                and all(handler[k] == 0 for k in fields), "COCOA_CALLBACK")


def pending(drawable):
    return (drawable["held"] == drawable["alive"] == 1
            and drawable["called"] == drawable["completed"] == drawable["drainReleased"] == 0)


def retired(drawable):
    return drawable["completed"] == 1 and (drawable["alive"] == 0 or
            (drawable["called"] == 1 and drawable["reportedDrawable"] == drawable["drawable"]))


def held_drawable(events, candidate, deferred, before, settle):
    require(len(events) == (4 if candidate else 3), "CLOSE_SEQUENCE")
    first, dispose, retirement, *retry = events
    held, host = first["drawable"], dispose["host"]
    require(first["attempt"] == "admitted-present" and held["serial"] > 0 and pending(held)
            and live(first["host"]) and first["host"]["visible"] == 1
            and dispose["attempt"] == "owner-dispose" and dispose["admissionClosed"] is True, "CLOSE_ADMISSION")
    if candidate:
        final = retry[0]
        require(dispose["outcome"] == "CloseInconclusive"
                and dispose["nativeOperation"] == "MTLCommandBuffer.presentCompletion"
                and pending(dispose["drawable"]) and live(host) and host["visible"] == 0, "CLOSE_PENDING")
        sample = retirement["drawable"]
        require(retirement["attempt"] == "retired" and live(retirement["host"])
                and retired(sample) and sample["drainReleased"] == 0
                and (not sample["called"] or sample["reportedDrawable"] == sample["drawable"]),
                "CLOSE_RETIREMENT")
        require(final["attempt"] == "owner-retry" and final["outcome"] == "definitive"
                and final["attempts"] > 0 and final["host"]["layerAttached"] == final["host"]["visible"] == 0
                and final["host"]["closeStarted"] == 1, "CLOSE_RETRY")
        observed = [dispose["drawable"], sample]
    else:
        drain = retirement["drain"]
        sample = drain["atDrainEnd"]
        require(dispose["outcome"] == "definitive" and host["visible"] == 0
                and host["layerAttached"] == host["closeStarted"] == 1, "CONTROL_DISPOSAL")
        require(retirement["attempt"] == "control-retirement" and live(drain["before"]) and live(drain["after"])
                and drain["outstanding"] == drain["queueCompleted"] == 1
                and sample["completed"] == sample["drainReleased"] == 1, "CONTROL_DRAIN")
        if deferred:
            require(retirement["outcome"] == "unqualified" and sample["called"] == 0
                    and sample["alive"] == sample["held"] == 1, "CONTROL_CALLBACK")
        else:
            require(retirement["outcome"] == "qualified" and retired(sample), "CONTROL_RETIREMENT")
        observed = [drain, sample]
    require(all(type(d[key]) is int and d[key] == held[key] for d in observed for key in ("drawable", "serial")),
            "DRAWABLE_IDENTITY")
    require(held["serial"] > before["acquisitionSequence"]
            and held["drawable"] not in (settle["drawable"], before["drawable"]["drawable"]), "CLOSE_ACQUISITION")
    snapshots = (held, dispose["drawable"], sample) if candidate else (held, sample)
    for snapshot in snapshots:
        check_callback(snapshot, held=True)
        require((snapshot["width"], snapshot["height"]) == (before["framebufferWidth"], before["framebufferHeight"]),
                "DRAWABLE_IDENTITY")


def measured_frame(frame, color, points, candidate):
    drawable, host = frame["drawable"], frame["host"]
    require(drawable["called"] == 1 and math.isfinite(drawable["presentedTime"]) and drawable["presentedTime"] > 0
            and drawable["reportedDrawable"] == drawable["drawable"] and host["visible"] == 1 and live(host),
            "VISIBLE_PRESENT")
    width, height = frame["framebufferWidth"], frame["framebufferHeight"]
    require((host["pointWidth"], host["pointHeight"]) == points and 0 < host["scale"] <= 8
            and type(width) is type(height) is int
            and width == drawable["width"] == host["layerWidth"] == int(host["pointWidth"] * host["scale"])
            and height == drawable["height"] == host["layerHeight"] == int(host["pointHeight"] * host["scale"]),
            "COCOA_EXTENT")
    capture = frame.get("capture") or {}
    require(capture.get("phase") == frame["phase"] and capture.get("uniform") is True and capture.get("rgba") == color
            and (capture.get("width"), capture.get("height")) == (width, height) and capture.get("vsync") is True
            and capture.get("order") in ("RGBA", "BGRA") and capture.get("rowPitch", 0) >= 4 * width
            and capture.get("digest") == hashlib.sha256(bytes.fromhex(color) * width * height).hexdigest(), "COCOA_CAPTURE")
    sequence = frame["candidateFrameSequence"]
    require(type(frame["acquisitionSequence"]) is int and frame["acquisitionSequence"] == drawable["serial"] > 0
            and (type(sequence) is int and sequence > 0 if candidate else sequence is None), "COCOA_ADVANCE")


def measured_frames(receipt, resize, deferred, candidate):
    transition = receipt["backingTransition"]
    phases = ["first-visible", "resized"] if resize else ["before-close", "after-reopen"]
    if resize and transition == "observed":
        phases.append("backing-scale-changed")
    else:
        require(transition == ("no-display-with-a-different-backing-scale" if resize else None), "COCOA_PHASES")
    if deferred:
        phases.pop()
    frames, settles = receipt["frames"], receipt["settles"]
    require([f["phase"] for f in frames] == phases, "COCOA_PHASES")
    require([s["phase"] for s in settles] == (phases[:1] if resize else phases)
            and all(s["visibilityGateSample"][key] == 1 for s in settles
                    for key in ("occlusionVisible", "windowVisible", "hasScreen", "appActive", "keyWindow")), "VISIBILITY")
    for settle, frame in zip(settles, frames):
        drawable = settle["drawable"]
        check_callback(drawable, held=False)
        require(settle["handlerWaitExpired"] is (drawable["called"] == 0), "COCOA_CALLBACK")
        require(drawable["atPresent"]["sampled"] == 1
                and 0 < drawable["serial"] < frame["acquisitionSequence"], "COCOA_SETTLE")
    used = set()
    for index, frame in enumerate(frames):
        measured_frame(frame, ("ff0000ff", "00ff00ff", "0000ffff")[index],
                       (512, 352) if resize and index else (320, 240), candidate)
        check_callback(frame["drawable"], held=False)
        # Each settle begins a fresh window and layer, with its own acquisition sequence.
        if index < len(settles):
            used = {settles[index]["drawable"]["drawable"]}
        number = frame["drawable"]["drawable"]
        require(number not in used, "COCOA_ACQUISITION")
        used.add(number)
    if resize:
        require(not receipt["close"] and frames[0]["host"]["scale"] == frames[1]["host"]["scale"] > 1,
                "RETINA_RESIZE")
        for previous, current in zip(frames, frames[1:]):
            require(current["framebufferWidth"] != previous["framebufferWidth"]
                    and current["acquisitionSequence"] > previous["acquisitionSequence"]
                    and (not candidate or current["candidateFrameSequence"] > previous["candidateFrameSequence"]),
                    "COCOA_ADVANCE")
        if transition == "observed":
            require(frames[1]["host"]["scale"] != frames[2]["host"]["scale"], "BACKING_SCALE")
    else:
        held_drawable(receipt["close"], candidate, deferred, frames[0], settles[0]["drawable"])
    require(receipt.get("lastObservedDrawable") == frames[-1]["drawable"], "COCOA_LAST_DRAWABLE")


def cocoa_assemblies(recorded, commit):
    require(isinstance(recorded, dict), "MANAGED_RECORD")
    for name, entry in recorded.items():
        require(re.fullmatch(r"MetalWindowSmoke|KhaozEngine(\.[A-Za-z0-9]+)+", name) and isinstance(entry, dict)
                and WSI_CHECK["digest"](entry.get("commit"), 40) and WSI_CHECK["digest"](entry.get("sha256"), 64),
                "MANAGED_RECORD")
    require(COCOA_ASSEMBLIES <= recorded.keys(), "MANAGED_MISSING")
    require(all(entry["commit"] == commit for entry in recorded.values()), "MANAGED_SOURCE")
    return {name: dict(commit=entry["commit"], sha256=entry["sha256"]) for name, entry in recorded.items()}


def cocoa(name, receipt, library, commit, host):
    provider, scenario = name.split("-", 1)
    require(receipt["actualProvider"] == receipt["provider"] == provider and receipt["scenario"] == scenario
            and receipt["loadedNative"] == library, "BINARY_IDENTITY")
    check_window_host(receipt, host, provider)
    assemblies = cocoa_assemblies(receipt.get("assemblies"), commit)
    deferred = (name == "managed-in-flight-close" and receipt["passed"] is False
                and receipt["stage"] == "control-retirement" and bool(receipt["error"]))
    require((deferred or (receipt["passed"] is True and receipt["stage"] == "complete" and receipt["error"] is None))
            and receipt["diagnosticCloseError"] is None and receipt["debugDevice"] is True
            and receipt["deviceClass"] == "MTLDebugDevice", "COCOA_RESULT")
    require(re.fullmatch(r"Apple M[0-9]+(?: Pro| Max| Ultra)?", receipt["gpu"])
            and re.fullmatch(r"macOS [0-9.]+", receipt["os"]), "PHYSICAL_HOST")
    resize = scenario == "retina-resize"
    measured_frames(receipt, resize, deferred, provider == "cpp")
    result = dict(platform="osx-arm64", provider=provider, device=receipt["gpu"], driver=receipt["os"],
                  tier="physical API debug", outcome="unqualified" if deferred else "passed", assemblies=assemblies)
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
    check_window_host(receipt, packed_gpu_window.STOCK_HOST, provider)
    return dict(platform=rid, provider=provider, outcome="passed", tier="physical sync", device=None, driver=None,
                gap="Private hardware identifiers withheld. Manual DPI and monitor changes are separate observations.")


def refused(name, reason):
    return dict(outcome="refused", reason=reason, gap=f"REPEAT {name} ({reason})")


def one_build(results):
    """Refuse every Cocoa row when two of them loaded different bytes for one assembly."""
    loaded = {(name, entry["sha256"]) for result in results.values() for name, entry in result.get("assemblies", {}).items()}
    if len(loaded) != len({name for name, _ in loaded}):
        results.update({name: refused(name, "MANAGED_MIXED") for name in COCOA if results[name]["outcome"] != "refused"})
    return results


def cocoa_captures(directory, library, commit, host):
    """Check the four captures of one host by the file names MetalWindowSmoke gives them."""
    results = {}
    for name in COCOA:
        try:
            results[name] = cocoa(name, read_json(directory / f"metal-{name}.json"), library, commit, host)
        except INVALID as error:
            results[name] = refused(name, getattr(error, "reason", "INVALID_RECEIPT"))
    return one_build(results)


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
                    result = cocoa(name, receipt, identity["libraries"]["osx-arm64"], identity["source"]["commit"],
                                   packed_gpu_window.STOCK_HOST)
                else:
                    result = physical_vulkan(name, receipt, identity["libraries"])
                results[name] = dict(result, receipt_sha256=digest)
            except INVALID as error:
                results[name] = refused(name, getattr(error, "reason", "INVALID_RECEIPT"))
        return one_build(results)
