"""Qualify the two scene renderers on the same Vulkan device and both window routes."""

import argparse
import json
from pathlib import Path

from compare_receipts import (ACCEPTED, DRIVER_KEYS, HOSTS, LAYER, WINDOW_TAGS, check_features, checked_stage,
                              digest, integer, matches_inputs, record)

RENDERERS = ("managed", "native")
PAIRS = tuple(((host, "managed"), (host, "native")) for host in HOSTS) + tuple(
    (("silk", renderer), ("sdl", renderer)) for renderer in RENDERERS)
FRAMES = 120
CAPTURES = {40: (480, 320), 45: (480, 320), 50: (480, 320),
            85: (600, 400), 100: (600, 400), 115: (600, 400)}
PROFILES = {
    "win-x64": ("win32-lavapipe", "win32-swiftshader"),
    "linux-x64": ("linux-x64-x11", "linux-x64-wayland"),
    "linux-arm64": ("linux-arm64-x11", "linux-arm64-wayland"),
}


def read_object(path):
    try:
        return record(json.loads(path.read_text(encoding="utf-8")))
    except (OSError, ValueError):
        return {}


def rows(receipt, key):
    return list(map(record, receipt[key])) if isinstance(receipt.get(key), list) else []


def scene_visible(rgba, width, height):
    # The middle below the HUD and preview must contain the lit scene, even if the overlay drew correctly.
    colors = set()
    for y in range(height * 3 // 8, height * 7 // 8):
        for x in range(width // 4, width * 3 // 4):
            offset = (y * width + x) * 4
            colors.add(rgba[offset:offset + 3])
            if len(colors) >= 16:
                return True
    return False


def pixel_stats(first, second):
    maximum = above_one = 0
    if first != second:
        for a, b in zip(memoryview(first).cast("I"), memoryview(second).cast("I"), strict=True):
            if a == b:
                continue
            worst = max(abs((a >> shift & 255) - (b >> shift & 255)) for shift in (0, 8, 16, 24))
            maximum = max(maximum, worst)
            above_one += worst > 1
    return maximum, above_one


def check_run(path, receipt, profile, kind, host, renderer, expected, failures):
    def fail(reason):
        failures.append(f"{host}:{renderer}:{reason}")

    if not receipt:
        fail("missing-receipt")
        return {}
    error = record(receipt.get("error"))
    if type(receipt.get("processExit")) is not int or receipt["processExit"] != 0 or error:
        fail(f"run:{error.get('operation', 'process-exit')}")
    if any(receipt.get(key) is not None for key in ("cleanupError", "deviceLoss")):
        fail("cleanup")
    if not matches_inputs(receipt, expected, profile, kind) or receipt.get("profile") != profile:
        fail("inputs")
    if (receipt.get("provider"), receipt.get("actualProvider"), receipt.get("pinned")) != ("cpp", "cpp", True):
        fail("provider")
    if (receipt.get("windowKind"), receipt.get("windowHandleTag")) != (kind, WINDOW_TAGS[kind]):
        fail("window")
    if receipt.get("windowHost") != host:
        fail("window-host")
    if receipt.get("windowRoute") != ("platform-window" if host == "sdl" else "borrowed-handles"):
        fail("window-route")
    if receipt.get("validation") != {"mode": "Sync", "layer": LAYER, "closed": True, "errors": 0}:
        fail("validation")
    if receipt.get("closed") is not True or (host == "sdl" and receipt.get("windowGone") is not True):
        fail("close")
    for failure in check_features(receipt, kind):
        fail(failure)
    if receipt.get("renderer") != renderer:
        fail("renderer")

    frames = rows(receipt, "sceneFrames")
    if [row.get("index") for row in frames] != list(range(FRAMES)):
        fail("frame-roster")
    for row in frames:
        index = row.get("index")
        if (row.get("renderer"), row.get("previewRenderer")) != (renderer, renderer):
            fail(f"frame-renderer:{index}")
        if not digest(row.get("packetDigest"), 16):
            fail(f"packet:{index}")
        if not all(integer(row.get(key), 1) for key in ("width", "height")):
            fail(f"extent:{index}")
    by_index = {row["index"]: row for row in frames if integer(row.get("index"), 0)}
    captures = rows(receipt, "captures")
    if [row.get("index") for row in captures] != list(CAPTURES):
        fail("capture-roster")

    captured = {}
    for index, (width, height) in CAPTURES.items():
        matching = [row for row in captures if row.get("index") == index]
        if len(matching) != 1:
            fail(f"missing-capture:{index}")
            continue
        row = matching[0]
        frame = by_index.get(index, {})
        if any((item.get("width"), item.get("height")) != (width, height) for item in (row, frame)):
            fail(f"capture-extent:{index}")
        if (frame.get("drawable") is not True or frame.get("presentAttempts") != 1 or frame.get("presents") != 1
                or frame.get("presentResult") not in ACCEPTED or not integer(frame.get("generation"), 1)):
            fail(f"capture-present:{index}")
        if row.get("sourceFormat") not in ("B8G8R8A8UNorm", "R8G8B8A8UNorm"):
            fail(f"capture-format:{index}")
        filename = f"{path.stem}-{index}.rgba"
        if row.get("file") != filename:
            fail(f"capture-file:{index}")
            continue
        try:
            rgba = path.with_name(filename).read_bytes()
        except OSError:
            fail(f"capture-file:{index}")
            continue
        if len(rgba) != width * height * 4:
            fail(f"capture-size:{index}")
            continue
        if not scene_visible(rgba, width, height):
            fail(f"scene:{index}")
        captured[index] = rgba
    for before, after in ((40, 45), (45, 50), (85, 100), (100, 115)):
        if before in captured and after in captured and captured[before] == captured[after]:
            fail(f"stale-capture:{after}")
    if 50 in by_index and 85 in by_index and integer(by_index[50].get("generation"), 1):
        if not integer(by_index[85].get("generation"), by_index[50]["generation"] + 1):
            fail("resize-generation")
    return captured


def pair_name(first, second):
    return f"{'/'.join(first)}:{'/'.join(second)}"


def check_pair(first, second, runs, images, failures, stats):
    label = pair_name(first, second)
    a, b = runs[first], runs[second]
    if a and b and any(a.get(key) != b.get(key) for key in DRIVER_KEYS):
        failures.append(f"{label}:driver")
    packets = [{row["index"]: row.get("packetDigest") for row in rows(run, "sceneFrames")
                if integer(row.get("index"), 0)} for run in (a, b)]
    for index, (width, height) in CAPTURES.items():
        if index not in images[first] or index not in images[second]:
            continue
        left, right = (values.get(index) for values in packets)
        if not digest(left, 16) or left != right:
            failures.append(f"{label}:packet:{index}")
            continue
        worst, above_one = pixel_stats(images[first][index], images[second][index])
        stats.append({"pair": label, "index": index, "maxChannelDifference": worst, "pixelsAboveOne": above_one})
        if worst > 2 or above_one > (width * height) // 1000:
            failures.append(f"{label}:pixels:{index}")


def compare(root, profile, kind, expected):
    failures = [] if checked_stage(expected, profile, kind) else ["unverified-stage"]
    stats, runs, images = [], {}, {}
    for host in HOSTS:
        for renderer in RENDERERS:
            key = host, renderer
            path = root / f"profile-scene-{profile}-{host}-{renderer}.json"
            runs[key] = read_object(path)
            images[key] = check_run(path, runs[key], profile, kind, host, renderer, expected, failures)
    for first, second in PAIRS:
        check_pair(first, second, runs, images, failures, stats)
    return {"profile": profile, "failures": failures, "comparisons": stats}


def check_profiles(root, rid):
    failures = []
    expected = [(pair_name(a, b), index) for a, b in PAIRS for index in CAPTURES]
    for profile in PROFILES[rid]:
        report = read_object(root / f"profile-scene-{profile}-comparison.json")
        if report.get("profile") != profile or not isinstance(report.get("failures"), list):
            failures.append(f"{profile}:missing-profile")
        elif report["failures"]:
            failures.append(f"{profile}:failed")
        elif [(row.get("pair"), row.get("index")) for row in rows(report, "comparisons")] != expected:
            failures.append(f"{profile}:incomplete-profile")
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("rid", choices=PROFILES)
    args = parser.parse_args()
    failures = check_profiles(args.root, args.rid)
    for failure in failures:
        print(failure)
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
