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
import packed_gpu_window
from packed_gpu_window import PROFILES, WINDOW_HOSTS, host_suffix
from packed_gpu_window_launch import window_launch_env
from packed_gpu_workspace import SYSTEM_ENV, process_env


REFUSALS = (CellRefusal, ValueError, KeyError, TypeError, OSError, subprocess.TimeoutExpired)


def record(error):
    return error.record() if isinstance(error, CellRefusal) else {"reason": "SHOWCASE_INPUT", "detail": str(error)}


def run_name(host, renderer):
    return host if renderer is None else f"{host}-{renderer}"


def evidence_file(evidence, stem, host, extension="json", renderer=None):
    suffix = host_suffix(host) + ("" if renderer is None else f"-{renderer}")
    return evidence / f"{stem}{suffix}.{extension}"


def launches():
    """Each window host with the default renderer, and the stock host again with the C++ renderer."""
    return [(host, None) for host in WINDOW_HOSTS] + [(packed_gpu_window.STOCK_HOST, "native")]


def player_arguments(handoff, profile, window_host):
    return ["--profile", profile, "--window-host", window_host, "--engine-commit", handoff["commit"],
            "--native-package", handoff["nativePackage"], "--package-sha256", handoff["packageSha256"],
            "--manifest-sha256", handoff["manifestSha256"], "--player-sha256", handoff["playerSha256"]]


def run_host(work, feed, manifest_hash, host, renderer=None):
    evidence, publish, run = work / "evidence", work / "player", work / f"run-{run_name(host, renderer)}"
    check_hash(feed / "manifest.json", manifest_hash, "FEED_MANIFEST_HASH")
    handoff = read_json(evidence / "handoff.json")
    check_hash(publish / "player.json", handoff["playerSha256"], "PLAYER_MANIFEST")
    require(handoff["manifestSha256"] == manifest_hash and handoff["commit"] == os.environ["GITHUB_SHA"],
            "FEED_CHECKOUT_IDENTITY", commit=handoff["commit"])
    shutil.copytree(publish, run)
    home, temporary = str(work / "player-home"), str(work / "temp")
    env = {**process_env(SYSTEM_ENV), "PATH": str(Path(os.environ["SYSTEMROOT"]) / "System32"),
           "HOME": home, "USERPROFILE": home, "APPDATA": home, "LOCALAPPDATA": home, "TEMP": temporary,
           "TMP": temporary, "KE_SHOWCASE_ROOM": "3D"}
    if renderer is not None:
        env["KE_RENDERER"] = renderer
    requested = None if host == packed_gpu_window.STOCK_HOST else host
    session, images = window_launch_env(PROFILES["win32-lavapipe"], env, os.environ, requested)
    command = [run / f"{APP}.exe", *player_arguments(handoff, "hosted-lavapipe", requested or "stock")]
    with evidence_file(evidence, "window", host, "log", renderer).open("w", encoding="utf-8") as log:
        result = subprocess.run(command, cwd=work / "player-cwd", env=env,
                                stdout=log, stderr=subprocess.STDOUT, timeout=300)
    receipt = run / "checks" / session["launch"] / "showcase.json"
    if receipt.is_file():
        shutil.copyfile(receipt, evidence_file(evidence, "showcase", host, renderer=renderer))
    require(result.returncode == 0 and receipt.is_file(), "PLAYER_EXIT", code=result.returncode)
    report = check_receipt(receipt, publish, handoff["playerSha256"], requested=requested, hosted=True, images=images,
                           launch=session["launch"], renderer=renderer)
    evidence_file(evidence, "hosted", host, renderer=renderer).write_text(json.dumps({"launch": session["launch"],
        "images": images, "receiptSha256": sha256(receipt), "capture": report["captures"][0]["image"]["sha256"]}),
        encoding="utf-8")
    print(f"Hosted lavapipe verified on the {host} window host, {report['renderers'][0]} renderer. "
          "Windows hardware verdict pending.")


def checked(evidence, host, renderer):
    """Whether the run left a receipt that passed. Its witness is written after the check."""
    receipt, witness = (evidence_file(evidence, stem, host, renderer=renderer) for stem in ("showcase", "hosted"))
    log = evidence_file(evidence, "window", host, "log", renderer)
    return (all(path.is_file() for path in (receipt, witness, log)) and read_json(witness)["receiptSha256"] == sha256(receipt)
            and read_json(receipt)["windowHost"] == host)


def hosted(work, feed, manifest_hash):
    refused = set()
    for host, renderer in launches():
        try:
            run_host(work, feed, manifest_hash, host, renderer)
        except REFUSALS as error:
            refused.add(run_name(host, renderer))
            print(json.dumps(dict(record(error), host=host, renderer=renderer)), file=sys.stderr)
    unchecked = [run_name(host, renderer) for host, renderer in launches()
                 if run_name(host, renderer) in refused or not checked(work / "evidence", host, renderer)]
    require(not unchecked, "HOSTED_RECEIPTS", hosts=unchecked)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    verbs = parser.add_subparsers(dest="phase", required=True)
    for phase in ("build", "hosted"):
        command = verbs.add_parser(phase)
        command.add_argument("--feed", type=Path, required=True)
        command.add_argument("--manifest-sha256", required=True)
        command.add_argument("--work", type=Path, required=True)
    check = verbs.add_parser("check")
    check.add_argument("--host", choices=WINDOW_HOSTS,
                       help="The value the player got for --window-host. Leave it out for a stock run")
    check.add_argument("--receipt", type=Path, required=True)
    check.add_argument("--player", type=Path, required=True)
    check.add_argument("--player-sha256", required=True)
    args = parser.parse_args()
    if args.phase == "check":
        report = check_receipt(args.receipt.resolve(), args.player.resolve(), args.player_sha256, requested=args.host)
        adapter = report["startup"]["started"]["adapter"]
        print(f"Windows hardware receipt verified on the {report['windowHost']} window host.")
        print(json.dumps({"adapter": adapter["name"], "driver": adapter["vulkan"]["driver"],
                          "presentCompletion": adapter["vulkan"]["presentation"]["completion"]}))
    elif args.phase == "build":
        work = args.work.resolve()
        player = build(work, args.feed.resolve(), args.manifest_sha256, shutil.which("dotnet"))
        handoff = dict(player, playerSha256=sha256(work / "player/player.json"))
        print(json.dumps({"playerSha256": handoff["playerSha256"], "commit": player["commit"],
                          "assemblies": len(player["managed"]), "files": len(player["files"])}))
        print("Hardware session:", " ".join([f".\\{APP}.exe", *player_arguments(handoff, "hardware", "stock")]))
    else:
        hosted(args.work.resolve(), args.feed.resolve(), args.manifest_sha256)


if __name__ == "__main__":
    try:
        main()
    except REFUSALS as error:
        print(json.dumps(record(error)), file=sys.stderr)
        sys.exit(21)
