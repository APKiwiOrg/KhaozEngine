"""Run the C++ provider on a driver whose present fences are hidden, and check that receipt.

The pass covers the present queue idle route only. It is not part of the paired qualification, which demands fences.
"""

import argparse
import os
from pathlib import Path
import sys

from app_process import application_env, run_app
from compare_receipts import ACCEPTED, LAYER, WINDOW_TAGS, integer, record

KINDS = {"x11": "X11", "wayland": "Wayland"}
STEPS = (("initial", "Windowed", (320, 240)), ("resized", "Windowed", (480, 360)),
         ("fullscreen", "BorderlessFullscreen", None), ("windowed", "Windowed", (480, 360)))
SETTLED_PRESENTS = 8


def check_steps(steps):
    steps = steps if isinstance(steps, list) else []
    if [record(step).get("phase") for step in steps] != [phase for phase, _, _ in STEPS]:
        yield "steps"
        return
    generation = presents = 0
    for step, (phase, mode, extent) in zip(steps, STEPS):
        shape = (step.get("width"), step.get("height"))
        covers = extent is None and all(integer(value, limit + 1) for value, limit in zip(shape, (480, 360)))
        if step.get("mode") != mode or not (covers or shape == extent):
            yield f"transition:{phase}"
        if not integer(step.get("generation"), generation + 1):
            yield f"generation:{phase}"
        if not integer(step.get("presents"), presents + SETTLED_PRESENTS) or step.get("driverResult") not in ACCEPTED:
            yield f"present:{phase}"
        generation, presents = step.get("generation") or 0, step.get("presents") or 0


def check_present_idle(receipt, kind):
    """List what keeps a receipt from proving the queue idle route through every swapchain it retired."""
    error = record(receipt.get("error"))
    if error:
        yield error.get("operation") or "receipt-error"
    if type(receipt.get("processExit")) is not int or receipt["processExit"] != 0:
        yield "process-exit"
    if (receipt.get("actualProvider"), receipt.get("pinned")) != ("cpp", True):
        yield "provider"
    if (receipt.get("windowKind"), receipt.get("windowHandleTag"), receipt.get("windowHost")) != (
            kind, WINDOW_TAGS[kind], "sdl"):
        yield "window"
    features = record(receipt.get("deviceFeatures"))
    if features.get("presentFence") is not None or features.get("presentQueueIdle") is not True:
        yield "route"
    if receipt.get("validation") != {"mode": "Sync", "layer": LAYER, "closed": True, "errors": 0}:
        yield "validation"
    if receipt.get("closed") is not True or receipt.get("windowGone") is not True:
        yield "close"
    yield from check_steps(receipt.get("presentIdle"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("session", choices=KINDS)
    parser.add_argument("profile")
    parser.add_argument("root", type=Path)
    parser.add_argument("fixture", type=Path, help="The loader fixture that hides the present fences")
    args = parser.parse_args()
    root = args.root.resolve()
    kind = KINDS[args.session]
    env = application_env("native", KE_GPU_FIXTURE_NO_PRESENT_FENCES="1",
                          KE_GPU_FIXTURE_SYSTEM_LOADER=os.environ["KHAOZ_NATIVE_VULKAN_LOADER"],
                          KHAOZ_NATIVE_VULKAN_LOADER=str(args.fixture.resolve(strict=True)))
    receipt = run_app(root / "wsi-managed/VulkanWindowSmoke.dll", root / f"profile-{args.profile}-present-idle.json",
                      ["cpp", kind, "--present-idle"], env, {"profile": args.profile, "route": "present-queue-idle"})
    failures = list(check_present_idle(receipt, kind))
    print(f"profile={args.profile} present-idle={' '.join(failures) if failures else 'passed'}", flush=True)
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
