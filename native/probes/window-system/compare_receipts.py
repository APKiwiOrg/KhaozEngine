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
LAYER = "VK_LAYER_KHRONOS_validation"


def digest(value, length):
    return isinstance(value, str) and re.fullmatch(rf"[0-9a-f]{{{length}}}", value) and any(
        digit != "0" for digit in value
    )


def integer(value, minimum):
    return type(value) is int and value >= minimum


def check_frame(frame, extent):
    width, height, vsync, rgba = extent
    if (frame.get("width"), frame.get("height"), frame.get("vsync")) != (width, height, vsync):
        yield "transition"
    if frame.get("present") != "accepted" or frame.get("driverResult") not in (0, 1000001003):
        yield "present"
    if frame.get("presentMode") not in ((2, 3) if vsync else (0, 1, 2)):
        yield "mode"
    expected_digest = hashlib.sha256(bytes.fromhex(rgba) * (width * height)).hexdigest()
    if (not integer(frame.get("rowPitch"), width * 4) or frame.get("order") not in ("RGBA", "BGRA")
            or frame.get("uniform") is not True or frame.get("rgba") != rgba
            or frame.get("digest") != expected_digest):
        yield "capture"


def check_receipt(receipt, provider, profile, kind, minimize):
    if (receipt.get("provider"), receipt.get("actualProvider"), receipt.get("pinned")) != (provider, provider, True):
        yield "provider"
    tag = {"Win32": 1, "X11": 2, "Wayland": 3}[kind]
    if (receipt.get("profile"), receipt.get("windowKind"), receipt.get("windowHandleTag")) != (profile, kind, tag):
        yield "window"
    if not (all(isinstance(receipt.get(key), str) and receipt[key] for key in ("os", "compositor", "session"))
            and integer(receipt.get("driverVersion"), 0) and digest(receipt.get("deviceUuid"), 32)
            and digest(receipt.get("driverUuid"), 32) and integer(receipt.get("abi"), 1)
            and digest(receipt.get("commit"), 40)
            and receipt.get("driverId") == (10 if profile.endswith("swiftshader") else 13)
            and integer(receipt.get("apiVersion"), (1 << 22) | (3 << 12))):
        yield "inputs"
    artifacts = receipt.get("artifacts", {})
    if not all(digest(artifacts.get(key), 64) for key in ("smoke", "native", "loader", "icd", "icdManifest", "validation",
                   "validationManifest", "vulkanManaged", "windowing")):
        yield "inputs"
    if not all(integer(receipt.get(key), 0) and receipt[key] < 0xffffffff for key in ("graphicsQueue", "presentQueue")):
        yield "queues"
    if receipt.get("validation") != {"mode": "Sync", "layer": LAYER, "closed": True, "errors": 0}:
        yield "validation"
    if receipt.get("closed") is not True:
        yield "close"
    minimized = receipt.get("minimizeObservation")
    if (receipt.get("minimize") != ("observed" if minimize else "unavailable-in-session")
            or (minimize and (not isinstance(minimized, dict) or minimized.get("renderSuppressed") is not True
                              or not all(integer(minimized.get(key), 0) for key in ("width", "height"))))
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


def compare(control, candidate, profile, kind, minimize):
    managed_error = control.get("error")
    cpp_error = candidate.get("error")
    if (managed_error and cpp_error and all(managed_error.get(key) == cpp_error.get(key)
                                           for key in ("operation", "call"))):
        return [f"shared:{managed_error['operation']}"]
    if cpp_error and not managed_error:
        control_failures = [f"managed:{failure}" for failure in check_receipt(control, "managed", profile, kind, minimize)]
        return [f"candidate-only:{cpp_error['operation']}", *control_failures]
    if managed_error:
        return [f"managed:{managed_error['operation']}"] + ([f"cpp:{cpp_error['operation']}"] if cpp_error else [])

    failures = [f"{provider}:{failure}" for provider, receipt in (("managed", control), ("cpp", candidate))
                for failure in check_receipt(receipt, provider, profile, kind, minimize)]
    keys = ("commit", "session", "os", "compositor", "driverVersion", "deviceUuid", "driverUuid", "driverId", "apiVersion", "abi", "artifacts")
    if any(control.get(key) != candidate.get(key) for key in keys):
        failures.append("cpp:inputs")
    if (control.get("graphicsQueue"), control.get("presentQueue")) != (
        candidate.get("graphicsQueue"), candidate.get("presentQueue")
    ):
        failures.append("cpp:queues")
    managed_modes = {frame["phase"]: frame.get("presentMode") for frame in control.get("frames", [])}
    for frame in candidate.get("frames", []):
        if frame.get("phase") in managed_modes and managed_modes[frame["phase"]] != frame.get("presentMode"):
            failures.append(f"cpp:mode:{frame['phase']}")
    return list(dict.fromkeys(failures))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile")
    parser.add_argument("kind", choices=("X11", "Wayland", "Win32"))
    parser.add_argument("control", type=Path)
    parser.add_argument("candidate", type=Path)
    args = parser.parse_args()
    try:
        control, candidate = (json.loads(path.read_text(encoding="utf-8")) for path in (args.control, args.candidate))
        failures = compare(control, candidate, args.profile, args.kind, args.kind == "Win32")
    except (OSError, ValueError, TypeError, AttributeError, KeyError) as error:
        print(f"harness:receipt: {error}")
        return 1
    print(f"profile={args.profile} comparison={' '.join(failures) if failures else 'qualified'}")
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
