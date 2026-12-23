"""Gate the managed and C++ AppWindow receipts from one WSI session."""

import argparse
import hashlib
import json
from pathlib import Path
import re


PHASES = {
    "initial": (320, 240, True, "ff0000ff"),
    "resized": (480, 360, True, "0000ffff"),
    "restored": (320, 240, True, "ff0000ff"),
    "immediate": (320, 240, False, "0000ffff"),
}
UNMINIMIZED = (320, 240, False, "ff0000ff")
SUCCESSOR = (320, 240, True, "0000ffff")
HOSTS = ("silk", "sdl")
WINDOW_TAGS = {"Win32": 1, "X11": 2, "Wayland": 3}
ACCEPTED = (0, 1000001003)
COST_FRAMES = 30
LAYER = "VK_LAYER_KHRONOS_validation"
VULKAN_13 = (1 << 22) | (3 << 12)
SURFACE_EXTENSIONS = {"Win32": "VK_KHR_win32_surface", "X11": "VK_KHR_xlib_surface",
                      "Wayland": "VK_KHR_wayland_surface"}
PRESENT_FENCES = ("VK_KHR_swapchain_maintenance1", "VK_EXT_swapchain_maintenance1")
RUN_KEYS = ("commit", "nativeInputs", "abi", "session", "os", "compositor", "artifacts")
DRIVER_KEYS = ("driverVersion", "deviceUuid", "driverUuid", "driverId", "apiVersion")
ARTIFACTS = ("smoke", "native", "loader", "icd", "icdManifest", "validation",
             "validationManifest", "vulkanManaged", "windowing")


def digest(value, length):
    return isinstance(value, str) and re.fullmatch(rf"[0-9a-f]{{{length}}}", value) and any(
        digit != "0" for digit in value
    )


def integer(value, minimum):
    return type(value) is int and value >= minimum


def record(value):
    return value if isinstance(value, dict) else {}


def profile_rid(profile, kind):
    return "win-x64" if kind == "Win32" else profile.rsplit("-", 1)[0]


def checked_stage(expected, profile, kind):
    stage = record(expected.get("stage"))
    producer = record(stage.get("producer"))
    rid = profile_rid(profile, kind)
    artifact = record(record(producer.get("rid_artifacts")).get(f"khaoz-native-stage-{rid}"))
    source = record(stage.get("consumer_source"))
    origin = record(stage.get("producer_source"))
    return (expected.get("profile") == profile and stage.get("rid") == rid and stage.get("abi") == expected.get("abi")
            and integer(stage.get("abi"), 1) and integer(stage.get("size"), 1)
            and digest(stage.get("sha256"), 64) and stage["sha256"] == record(expected.get("artifacts")).get("native")
            and producer.get("repository") == "APKiwiOrg/KhaozEngine" and producer.get("workflow") == "product-ci.yml"
            and integer(producer.get("run"), 1) and integer(producer.get("attempt"), 1)
            and integer(artifact.get("id"), 1) and digest(artifact.get("sha256"), 64)
            and source.get("commit") == expected.get("commit") and source.get("native_inputs") == expected.get("nativeInputs")
            and all(digest(row.get(key), 40) for row in (source, origin) for key in ("commit", "tree", "native_inputs"))
            and origin["native_inputs"] == source["native_inputs"])


def matches_inputs(receipt, expected, profile, kind):
    loaded = record(receipt.get("loadedNative"))
    native = record(receipt.get("artifacts")).get("native")
    rid = profile_rid(profile, kind)
    return (all(key in expected and receipt.get(key) == expected[key] for key in RUN_KEYS)
            and (loaded.get("rid"), loaded.get("abi"), loaded.get("sha256")) == (rid, expected["abi"], native)
            and all(digest(receipt["artifacts"].get(key), 64) for key in ARTIFACTS)
            and all(isinstance(receipt.get(key), str) and receipt[key] for key in ("os", "compositor", "session"))
            and digest(receipt.get("commit"), 40) and digest(receipt.get("nativeInputs"), 40)
            and integer(receipt.get("driverVersion"), 0) and digest(receipt.get("deviceUuid"), 32)
            and digest(receipt.get("driverUuid"), 32)
            and receipt.get("driverId") == (10 if profile.endswith("swiftshader") else 13)
            and integer(receipt.get("apiVersion"), VULKAN_13))


def check_features(receipt, kind):
    instance = receipt.get("instanceFeatures") or {}
    if (not integer(instance.get("apiVersion"), VULKAN_13)
            or instance.get("surfaceExtension") != SURFACE_EXTENSIONS[kind]
            or instance.get("surface") is not True or instance.get("syncValidation") is not True):
        yield "instance-features"
    device = receipt.get("deviceFeatures") or {}
    if (any(device.get(key) is not True for key in ("swapchain", "dynamicRendering", "synchronization2", "timelineSemaphore"))
            or device.get("presentFence") not in PRESENT_FENCES):
        yield "device-features"


def check_frame(frame, extent):
    width, height, vsync, rgba = extent
    if (frame.get("width"), frame.get("height"), frame.get("vsync")) != (width, height, vsync):
        yield "transition"
    if frame.get("present") != "accepted" or frame.get("driverResult") not in ACCEPTED:
        yield "present"
    modes = frame.get("supportedPresentModes")
    ladder = (3, 2) if vsync else (1, 0, 2)
    if (not isinstance(modes, list) or not all(integer(mode, 0) for mode in modes)
            or 2 not in modes or len(modes) != len(set(modes))):
        yield "supported-modes"
    elif not integer(frame.get("presentMode"), 0) or frame["presentMode"] != next(mode for mode in ladder if mode in modes):
        yield "mode"
    expected_digest = hashlib.sha256(bytes.fromhex(rgba) * (width * height)).hexdigest()
    if (not integer(frame.get("rowPitch"), width * 4) or frame.get("order") not in ("RGBA", "BGRA")
            or frame.get("uniform") is not True or frame.get("rgba") != rgba
            or frame.get("digest") != expected_digest):
        yield "capture"


def check_window(window, provider, kind, host):
    """Check what one opened window reported about itself, its device and its close."""
    if (window.get("actualProvider"), window.get("pinned")) != (provider, True):
        yield "provider"
    if (window.get("windowKind"), window.get("windowHandleTag")) != (kind, WINDOW_TAGS[kind]):
        yield "window"
    if window.get("windowHost") != host:
        yield "window-host"
    if window.get("windowRoute") != ("platform-window" if (host, provider) == ("sdl", "cpp") else "borrowed-handles"):
        yield "window-route"
    if window.get("validation") != {"mode": "Sync", "layer": LAYER, "closed": True, "errors": 0}:
        yield "validation"
    if window.get("closed") is not True:
        yield "close"
    if host == "sdl":
        present = record(window.get("lastPresent"))
        if present.get("presents") != 1 or present.get("driverResult") not in ACCEPTED:
            yield "last-present"
        if record(window.get("closingWork")).get("finishedAtClose") is not False:
            yield "pending-close"
        if window.get("windowGone") is not True:
            yield "window-gone"


def check_successor(window, provider, kind, host):
    if not isinstance(window, dict):
        yield "successor"
        return
    failures = list(check_window(window, provider, kind, host))
    frames = window.get("frames") or []
    if [frame.get("phase") for frame in frames] != ["successor"]:
        failures.append("roster")
    else:
        if not integer(frames[0].get("generation"), 1):
            failures.append("generation")
        failures.extend(check_frame(frames[0], SUCCESSOR))
    yield from (f"successor:{failure}" for failure in failures)


def check_generation_costs(costs, minimize):
    """Allow one generation per change, one more where an expose can arrive late, and none while idle."""
    steps = ["initial", "resized", "restored", "idle", "immediate"] + ["unminimized"] * minimize
    costs = costs if isinstance(costs, list) else []
    if [cost.get("step") for cost in costs] != steps:
        yield "generation-costs"
        return
    for cost in costs:
        least, most = {"idle": (0, 0), "immediate": (1, 1)}.get(cost["step"], (1, 2))
        generations = cost.get("generations")
        if not integer(cost.get("frames"), COST_FRAMES) or not integer(generations, least) or generations > most:
            yield f"generation-cost:{cost['step']}"


def minimize_observed(observation, host):
    """The SDL host reports no drawable while its window is minimized."""
    observation = record(observation)
    extent = [observation.get(key) for key in ("width", "height")]
    return (observation.get("renderSuppressed") is True and all(integer(value, 0) for value in extent)
            and (host != "sdl" or extent == [0, 0]))


def check_receipt(receipt, provider, profile, kind, minimize, expected, host):
    if type(receipt.get("processExit")) is not int or receipt["processExit"] != 0:
        yield "process-exit"
    error = receipt.get("error")
    if error:
        yield error.get("operation") or "receipt-error"
    if not matches_inputs(receipt, expected, profile, kind):
        yield "inputs"
    if error:
        if (receipt.get("validation") or {}).get("errors"):
            yield "validation"
        return
    if receipt.get("provider") != provider:
        yield "provider"
    if receipt.get("profile") != profile:
        yield "window"
    yield from check_window(receipt, provider, kind, host)
    if host == "sdl":
        yield from check_successor(receipt.get("successor"), provider, kind, host)
        if provider == "cpp":
            yield from check_generation_costs(receipt.get("generationCosts"), minimize)
    yield from check_features(receipt, kind)
    if not all(integer(receipt.get(key), 0) and receipt[key] < 0xffffffff for key in ("graphicsQueue", "presentQueue")):
        yield "queues"
    minimized = receipt.get("minimizeObservation")
    if (receipt.get("minimize") != ("observed" if minimize else "unavailable-in-session")
            or (minimize and not minimize_observed(minimized, host))
            or (not minimize and minimized is not None)):
        yield "minimize"

    phases = dict(PHASES, unminimized=UNMINIMIZED) if minimize else PHASES
    rows = receipt.get("frames", [])
    observed = [frame.get("phase") for frame in rows]
    if len(observed) != len(set(observed)) or any(phase not in phases for phase in observed):
        yield "roster"
    if observed != [phase for phase in phases if phase in observed]:
        yield "order"
    frames = {frame.get("phase"): frame for frame in rows}
    previous_generation = 0
    for phase, extent in phases.items():
        if phase not in frames:
            yield f"transition:{phase}"
            continue
        frame = frames[phase]
        generation = frame.get("generation")
        minimum = previous_generation + int(phase != "unminimized")
        if not integer(generation, minimum):
            yield f"generation:{phase}"
        else:
            previous_generation = generation
        for failure in check_frame(frame, extent):
            yield f"{failure}:{phase}"


def outcome(receipt):
    error = record(receipt.get("error"))
    status = receipt.get("processExit")
    return (error.get("operation"), error.get("call"), error.get("result"), (type(status), status), error.get("type"))


def compare(control, candidate, profile, kind, minimize, expected, host):
    control, candidate, expected = map(record, (control, candidate, expected))
    stage_verified = checked_stage(expected, profile, kind)
    failures = [] if stage_verified else ["harness:unverified-stage"]
    rows = {}
    for provider, receipt in (("managed", control), ("cpp", candidate)):
        try:
            rows[provider] = list(check_receipt(receipt, provider, profile, kind, minimize, expected, host))
        except (ValueError, TypeError, KeyError, AttributeError):
            rows[provider] = ["receipt"]

    unmatched = {"inputs", "receipt", "provider", "window", "window-host", "window-route"}
    same_inputs = (stage_verified and all(not unmatched & set(row) for row in rows.values())
                   and (control.get("profile"), candidate.get("profile")) == (profile, profile)
                   and all(control.get(key) == candidate.get(key) for key in DRIVER_KEYS)
                   and control.get("windowHandleTag") == candidate.get("windowHandleTag") == WINDOW_TAGS[kind]
                   and control.get("windowKind") == candidate.get("windowKind") == kind
                   and control.get("windowHost") == candidate.get("windowHost") == host
                   and control.get("pinned") is candidate.get("pinned") is True
                   and (control.get("provider"), candidate.get("provider")) == ("managed", "cpp")
                   and (control.get("actualProvider"), candidate.get("actualProvider")) == ("managed", "cpp"))
    if not same_inputs and not control.get("error") and not candidate.get("error"):
        if any(control.get(key) != candidate.get(key) for key in DRIVER_KEYS):
            rows["cpp"].append("inputs")
    managed_outcome, cpp_outcome = outcome(control), outcome(candidate)
    if same_inputs and managed_outcome[0] and managed_outcome == cpp_outcome:
        failures.append(f"shared:{managed_outcome[0]}")
        rows["managed"].remove(managed_outcome[0])
        rows["cpp"].remove(cpp_outcome[0])
    elif same_inputs and cpp_outcome[0] and not rows["managed"]:
        failures.append(f"candidate-only:{cpp_outcome[0]}")
        rows["cpp"].remove(cpp_outcome[0])

    if same_inputs and not any(row.get("error") for row in (control, candidate)):
        if (control.get("graphicsQueue"), control.get("presentQueue")) != (
            candidate.get("graphicsQueue"), candidate.get("presentQueue")
        ):
            rows["cpp"].append("queues")
        managed_modes = {frame.get("phase"): frame.get("presentMode") for frame in control.get("frames", [])}
        for frame in candidate.get("frames", []):
            phase = frame.get("phase")
            mode = frame.get("presentMode")
            reference = managed_modes.get(phase)
            if phase is not None and integer(mode, 0) and integer(reference, 0) and mode != reference:
                rows["cpp"].append(f"mode:{phase}")
    failures.extend(f"{provider}:{failure}" for provider, row in rows.items() for failure in row)
    return list(dict.fromkeys(failures))


def qualify(run, profile, kind, expected):
    """Run and gate both providers on every window host."""
    return {host: compare(run(host, "managed"), run(host, "cpp"), profile, kind, kind == "Win32", expected, host)
            for host in HOSTS}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile")
    parser.add_argument("kind", choices=("X11", "Wayland", "Win32"))
    parser.add_argument("control", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("expected", type=Path)
    parser.add_argument("--host", choices=HOSTS, required=True, help="The window host both receipts must name")
    args = parser.parse_args()

    def read(path, provider):
        try:
            return json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            print(f"{provider}:receipt: {error}")
            return {"error": {"operation": "receipt"}}

    control = read(args.control, "managed")
    candidate = read(args.candidate, "cpp")
    expected = read(args.expected, "harness")
    failures = compare(control, candidate, args.profile, args.kind, args.kind == "Win32", expected, args.host)
    print(f"profile={args.profile} host={args.host} comparison={' '.join(failures) if failures else 'qualified'}")
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
