"""Require that every packed window cell of a system also opened its window on the engine's own defaults."""

import argparse
import json
from pathlib import Path
import sys

from packed_gpu_assets import CellRefusal, LIBRARIES, read_feed, read_json, require
import packed_gpu_window
from packed_gpu_window import PROFILES, check_window_receipt, read_window_receipt

SCENARIO = "stock-window"
LAUNCH = "KE_PACKED_WINDOW_LAUNCH"
# A game sets neither, and each one would replace a default that the start has to show.
VARIABLES = ("KE_GRAPHICS_BACKEND", "KE_WINDOW_PROVIDER")
# The window cells without this start, and the reason that their receipt and the job summary give.
SKIPPED = dict.fromkeys(("win32-lavapipe", "win32-swiftshader"),
                        "The packaged Showcase starts the stock window host on Windows.")


def check_stock_window(report, exit_code, profile, session, images, version, abi, native, digest, log):
    """Check a window that opened with neither variable set. The host, the device and the variables come from the player."""
    window = (report.get("packed") or {}).get("window") or {}
    environment = window.get("environment") or {}
    named = {name: environment[name] for name in VARIABLES if name in environment}
    require(not named, "STOCK_VARIABLE", actual=named)
    check_window_receipt(report, exit_code, profile, session, images, version, abi, native, digest, log,
                         packed_gpu_window.STOCK_HOST, stock=True)
    # Every start gets a new launch value, so only a list this process read can hold it.
    require(environment.get(LAUNCH) == session["launch"], "STOCK_ENVIRONMENT", expected=session["launch"],
            actual=environment.get(LAUNCH))


def check_cell(evidence, name, manifest, digest):
    """Replay the stock start of a finished window cell. Return its window, or None for a cell that skips it by name."""
    path = evidence / "cell.json"
    result = read_json(path).get("stockWindow") if path.is_file() else None
    if name in SKIPPED:
        require(result == {"skipped": SKIPPED[name]}, "STOCK_WINDOW_SKIP", profile=name, expected=SKIPPED[name], actual=result)
        return None
    require(isinstance(result, dict) and list(result) == ["exit"], "STOCK_WINDOW_MISSING", profile=name, actual=result)
    launch = read_json(evidence / f"{SCENARIO}-profile.json")
    require(launch["profile"] == name, "WINDOW_PROFILE", expected=name, actual=launch["profile"])
    log = evidence / f"{SCENARIO}.log"
    report = read_window_receipt(evidence / f"{SCENARIO}.json", result["exit"], log)
    native = Path(((report.get("started") or {}).get("nativeModule") or {}).get("path", ""))
    check_stock_window(report, result["exit"], PROFILES[name], launch["session"], launch["vulkan"], manifest["version"],
                       manifest["abi"], native, digest, log)
    return report


def check_system(work, rid, manifest, digest):
    """Check the window cells the system has to have, whatever the job was asked to run. Return one line for each."""
    lines = []
    for name in (name for name, profile in PROFILES.items() if profile.rid == rid):
        report = check_cell(work / name / "evidence", name, manifest, digest)
        if report is None:
            lines.append(f"{name}: no stock start. {SKIPPED[name]}")
            continue
        window, device = report["packed"]["window"], report["started"]["device"]["type"].rsplit(".", 1)[1]
        lines.append(f"{name}: stock start on the {window['windowHost']} host with {device}, "
                     f"presentation {window['displayedPresentation']}")
    return lines


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("work", type=Path)
    parser.add_argument("feed", type=Path)
    parser.add_argument("rid", choices=LIBRARIES)
    args = parser.parse_args()
    try:
        feed = args.feed.resolve()
        manifest, _, digest = read_feed(feed, feed / "manifest.json", args.rid)
        lines = check_system(args.work.resolve(), args.rid, manifest, digest)
    except CellRefusal as error:
        refusal = error
    except (AttributeError, KeyError, OSError, TypeError, ValueError) as error:
        refusal = CellRefusal("CELL_INPUT", detail=str(error))
    else:
        print("\n".join(f"- {line}" for line in lines))
        return 0
    print(json.dumps({**refusal.record(), "rid": args.rid}), file=sys.stderr)
    return 22


if __name__ == "__main__":
    sys.exit(main())
