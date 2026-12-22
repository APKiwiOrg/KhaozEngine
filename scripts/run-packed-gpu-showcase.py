#!/usr/bin/env python3
"""Publish the player, run its bounded Win32 check or verify an owner's receipt."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

from packed_gpu_assets import CellRefusal, check_hash, read_json, require, sha256
from packed_gpu_showcase_build import APP, build
from packed_gpu_showcase_receipt import check_receipt
from packed_gpu_window import PROFILES
from packed_gpu_window_launch import window_launch_env
from packed_gpu_workspace import SYSTEM_ENV, process_env


def hosted(work, feed, manifest_hash):
    evidence, publish, run = work / "evidence", work / "player", work / "run"
    check_hash(feed / "manifest.json", manifest_hash, "FEED_MANIFEST_HASH")
    handoff = read_json(evidence / "handoff.json")
    check_hash(publish / "player.json", handoff["playerSha256"], "PLAYER_MANIFEST")
    require(handoff["manifestSha256"] == manifest_hash and handoff["commit"] == os.environ["GITHUB_SHA"],
            "FEED_CHECKOUT_IDENTITY", commit=handoff["commit"])
    shutil.copytree(publish, run)
    home, temporary = str(work / "player-home"), str(work / "temp")
    env = {**process_env(SYSTEM_ENV), "PATH": str(Path(os.environ["SYSTEMROOT"]) / "System32"),
           "HOME": home, "USERPROFILE": home, "APPDATA": home, "LOCALAPPDATA": home, "TEMP": temporary,
           "TMP": temporary, "KE_GRAPHICS_BACKEND": "vulkan-native", "KE_SHOWCASE_ROOM": "3D"}
    session, images = window_launch_env(PROFILES["win32-lavapipe"], env, os.environ)
    command = [run / f"{APP}.exe", "--profile", "hosted-lavapipe", "--provider", "cpp-vulkan",
               "--engine-commit", handoff["commit"], "--native-package", handoff["nativePackage"],
               "--package-sha256", handoff["packageSha256"], "--manifest-sha256", manifest_hash,
               "--player-sha256", handoff["playerSha256"]]
    with (evidence / "window.log").open("w", encoding="utf-8") as log:
        result = subprocess.run(command, cwd=work / "player-cwd", env=env,
                                stdout=log, stderr=subprocess.STDOUT, timeout=300)
    receipt = run / "checks" / session["launch"] / "showcase.json"
    if receipt.is_file():
        shutil.copyfile(receipt, evidence / receipt.name)
    require(result.returncode == 0 and receipt.is_file(), "PLAYER_EXIT", code=result.returncode)
    report = check_receipt(receipt, publish, handoff["playerSha256"], hosted=True, images=images, launch=session["launch"])
    (evidence / "hosted.json").write_text(json.dumps({"launch": session["launch"], "images": images,
        "receiptSha256": sha256(receipt), "capture": report["captures"][0]["image"]["sha256"]}), encoding="utf-8")
    print("Hosted lavapipe verified. Windows hardware verdict pending.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    verbs = parser.add_subparsers(dest="phase", required=True)
    for phase in ("build", "hosted"):
        command = verbs.add_parser(phase)
        command.add_argument("--feed", type=Path, required=True)
        command.add_argument("--manifest-sha256", required=True)
        command.add_argument("--work", type=Path, required=True)
    check = verbs.add_parser("check")
    check.add_argument("--receipt", type=Path, required=True)
    check.add_argument("--player", type=Path, required=True)
    check.add_argument("--player-sha256", required=True)
    args = parser.parse_args()
    if args.phase == "check":
        check_receipt(args.receipt.resolve(), args.player.resolve(), args.player_sha256)
        print("Windows hardware receipt verified.")
    elif args.phase == "build":
        work = args.work.resolve()
        player = build(work, args.feed.resolve(), args.manifest_sha256, shutil.which("dotnet"))
        print(json.dumps({"playerSha256": sha256(work / "player/player.json"), "commit": player["commit"],
                          "assemblies": len(player["managed"]), "files": len(player["files"])}))
    else:
        hosted(args.work.resolve(), args.feed.resolve(), args.manifest_sha256)


if __name__ == "__main__":
    try:
        main()
    except CellRefusal as error:
        print(json.dumps(error.record()), file=sys.stderr)
        sys.exit(21)
    except (ValueError, KeyError, TypeError, OSError, subprocess.TimeoutExpired) as error:
        print(json.dumps({"reason": "SHOWCASE_INPUT", "detail": str(error)}), file=sys.stderr)
        sys.exit(21)
