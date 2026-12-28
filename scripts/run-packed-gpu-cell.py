#!/usr/bin/env python3
"""Restore, publish and run one isolated packed desktop GPU cell."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from zipfile import BadZipFile

from packed_gpu_assets import (CellRefusal, LIBRARIES, NATIVE, NOTICE_FILE, check_hash, check_restore_origin, read_feed, read_json,
                               require, resolve_assets, write_restore_config)
from packed_gpu_receipt import (APP, STOCK_GAPS, check_managed_publish, check_native_publish, check_success, check_windows_loader,
                                missing_witness, provider_for, substituted_image, validation_requested, wrong_provider,
                                wrong_stock_defaults)
from packed_gpu_refusals import CASES, launch_probes
from packed_gpu_stock_window import SCENARIO as STOCK_WINDOW, SKIPPED, check_stock_window
import packed_gpu_window
from packed_gpu_window import PROFILES, check_window_receipt, read_window_receipt
from packed_gpu_window_launch import window_launch_env
from packed_gpu_workspace import SYSTEM_ENV, find_sdk, process_env, sdk_run, workspace

ROOT = Path(__file__).resolve().parents[1]
SMOKE = ROOT / "native/gpu-smoke"
GPU_ENV = ("MTL_DEBUG_LAYER", "KE_METAL_VALIDATION", "KE_VULKAN_VALIDATION", "KE_VULKAN_DEVICE",
           "VK_DRIVER_FILES", "VK_LAYER_PATH")


def prepare_project(work, feed, sdk_version, window):
    sources = work / "consumer"
    sources.mkdir()
    for subdir in ("startup", "qualification"):
        (sources / subdir).mkdir()
        for source in sorted((SMOKE / subdir).glob("*.cs")):
            shutil.copyfile(source, sources / subdir / source.name)
    project = sources / "startup/DesktopGpuStartupSmoke.csproj"
    shutil.copyfile(SMOKE / "startup" / project.name, project)
    shaders = project.parent / "shaders"
    shaders.mkdir()
    shutil.copyfile(SMOKE / "startup/shaders/packed-compute.json", shaders / "packed-compute.json")
    if window:
        shared = sources / "window-system"
        shared.mkdir()
        probes = ROOT / "native/probes/window-system"
        for folder, name in (("managed-shared", "WindowCapture.cs"), ("managed-shared", "PlatformWindow.cs"),
                             ("managed-shared", "WindowRoute.cs"), ("managed-metal", "CocoaOwnerClose.cs")):
            shutil.copyfile(probes / folder / name, shared / name)
    (sources / "global.json").write_text(json.dumps({"sdk": {"version": sdk_version, "rollForward": "disable"}}),
                                         encoding="utf-8")
    config = sources / "NuGet.Config"
    write_restore_config(config, feed)
    return project, config


def build_cell(args, work, feed, manifest, packages, digest, dotnet):
    project, config = prepare_project(work, feed, find_sdk(dotnet, args.sdk_version, work), args.window)
    jit = args.mode == "jit"
    common = [project, "-r", args.rid, "-p:Configuration=Release", f"-p:PublishAot={str(not jit).lower()}",
              f"-p:SelfContained={str(not jit).lower()}", f"-p:UseAppHost={str(not jit).lower()}",
              "-p:KhaozPackedGpuSmoke=true", f"-p:KhaozQualificationVersion={manifest['version']}",
              "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
              "-p:DisableImplicitNuGetFallbackFolder=true"]
    if args.refusals:
        common.append("-p:KhaozPackedGpuRefusals=true")
    if args.window:
        common.append("-p:KhaozPackedGpuWindow=true")
    if (args.rid, args.mode) in STOCK_GAPS:
        common.append("-p:KhaozPackedGpuWithoutStock=true")
    cache = work / "cache"
    sdk_run(dotnet, ["restore", *common, "--configfile", config, "--no-http-cache", "--packages", cache],
            project, work, "restore")
    assets = read_json(project.parent / "obj/project.assets.json")
    version = manifest["version"]
    check_restore_origin(assets, project, cache, config, feed, version)
    resolved = resolve_assets(assets, cache, feed, packages, version, args.rid)
    native = f"runtimes/{args.rid}/native/{LIBRARIES[args.rid]}"
    native_assets = resolved[f"{NATIVE}/{version}"]
    record = native_assets.get(native)
    require(record is not None and record["publish"] and record["sha256"] == digest,
            "NATIVE_ASSET", rid=args.rid, actual=record, expected=digest)
    write_json(work / "evidence/resolved-assets.json", resolved)
    publish = work / "publish"
    sdk_run(dotnet, ["publish", *common, "--no-restore", "-o", publish], project, work, "publish")
    if jit:
        check_managed_publish(publish, resolved)
    notices_digest = native_assets[NOTICE_FILE]["sha256"]
    image = check_native_publish(publish, args.rid, digest, notices_digest)
    return publish, image, notices_digest


def runtime_only(dotnet, work):
    sdk_root = dotnet.parent
    versions = [path.name for path in (sdk_root / "shared/Microsoft.NETCore.App").iterdir()
                if re.fullmatch(r"10\.0\.\d+", path.name)]
    require(versions, "PLAYER_RUNTIME", root=str(sdk_root))
    version = max(versions, key=lambda item: tuple(map(int, item.split("."))))
    root = work / "player-runtime"
    root.mkdir()
    shutil.copy2(dotnet, root / dotnet.name)
    for directory in (f"host/fxr/{version}", f"shared/Microsoft.NETCore.App/{version}"):
        shutil.copytree(sdk_root / directory, root / directory)
    return root / dotnet.name


def player_launch_env(work, rid, *, stock=False):
    pin, _, _, _, _ = provider_for(rid)
    temporary = str(work / "temp")
    runtime_path = Path(os.environ["SYSTEMROOT"]) / "System32" if os.name == "nt" else work / "empty-path"
    home = str(work / "player-home")
    return {**process_env((*SYSTEM_ENV, *GPU_ENV)), "PATH": str(runtime_path),
            "HOME": home, "USERPROFILE": home, "APPDATA": home, "LOCALAPPDATA": home,
            "TMP": temporary, "TEMP": temporary, "TMPDIR": temporary, **({} if stock else {"KE_GRAPHICS_BACKEND": pin})}


def launch(command, scenario, version, work, env):
    output = work / "evidence" / f"{scenario}.json"
    log = work / "evidence" / f"{scenario}.log"
    with log.open("w", encoding="utf-8") as stream:
        result = subprocess.run([*command, scenario, version, output], cwd=work / "player-cwd", env=env,
                                stdout=stream, stderr=subprocess.STDOUT, timeout=180)
    if scenario in ("window", STOCK_WINDOW):
        return read_window_receipt(output, result.returncode, log), result.returncode
    require(output.is_file(), "PLAYER_RECEIPT", scenario=scenario, exit=result.returncode, log=str(log))
    return read_json(output), result.returncode


def headless_run(args, command, scenario, work, manifest, image, digest):
    """Run one headless scenario and return its checked receipt, its exit code and that check."""
    stock = scenario == "stock"
    env = player_launch_env(work, args.rid, stock=stock)
    requested = validation_requested(args.rid, env)
    report, exit_code = launch(command, scenario, manifest["version"], work, env)

    def verify(receipt):
        check_success(receipt, exit_code, args.rid, args.mode, manifest["version"], manifest["abi"], image, digest,
                      requested, stock=stock)

    verify(report)
    if args.rid == "win-x64":
        check_windows_loader(report["packed"]["windowsVulkan"], Path(os.environ["SYSTEMROOT"]) / "System32",
                             os.environ.get("KE_PACKED_WINDOWS_PROFILE"), requested)
    return report, exit_code, verify


def window_run(args, command, scenario, work, manifest, image, digest):
    """Run one window scenario in its own process, check its receipt and return its exit code."""
    stock, host = scenario == STOCK_WINDOW, packed_gpu_window.STOCK_HOST
    profile, evidence = PROFILES[args.window], work / "evidence"
    env = player_launch_env(work, args.rid, stock=stock)
    session, images = window_launch_env(profile, env, os.environ, None if stock else host)
    write_json(evidence / f"{scenario}-profile.json", {"profile": args.window, "session": session, "vulkan": images})
    report, exit_code = launch(command, scenario, manifest["version"], work, env)
    receipt = (report, exit_code, profile, session, images, manifest["version"], manifest["abi"], image, digest,
               evidence / f"{scenario}.log")
    if stock:
        check_stock_window(*receipt)
    else:
        check_window_receipt(*receipt, host)
    return exit_code


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def run_cell(args):
    profile = PROFILES[args.window] if args.window else None
    if profile:
        require(args.mode == "jit" and args.rid == profile.rid, "WINDOW_PROFILE",
                profile=args.window, expected_rid=profile.rid, actual_rid=args.rid, actual_mode=args.mode)
    work, feed = args.work.resolve(), args.feed.resolve()
    workspace(work, feed)
    manifest_path = args.manifest.parent.resolve() / args.manifest.name
    if args.refusals:
        check_hash(manifest_path, args.refusals, "FEED_MANIFEST_HASH")
    manifest, packages, digest = read_feed(feed, manifest_path, args.rid)
    write_json(work / "evidence/feed.json", manifest)
    dotnet = shutil.which("dotnet")
    require(dotnet is not None, "SDK_PATH")
    dotnet = Path(dotnet).resolve()
    publish, image, notices_digest = build_cell(args, work, feed, manifest, packages, digest, dotnet)
    executable = APP + (".exe" if args.rid == "win-x64" else "")
    command = [runtime_only(dotnet, work), publish / f"{APP}.dll"] if args.mode == "jit" else [publish / executable]
    env = player_launch_env(work, args.rid)
    version = manifest["version"]
    if args.refusals:
        launch_probes(work, command, env, manifest_path, manifest, args.rid, image)
        return
    if profile:
        if args.publish_only:
            write_json(work / "evidence/cell.json", {"rid": args.rid, "mode": args.mode, "profile": args.window,
                       "result": "published", "command": list(map(str, command)), "native": str(image),
                       "nativeSha256": digest, "noticesSha256": notices_digest})
            return

        def start(scenario):
            return window_run(args, command, scenario, work, manifest, image, digest)

        cell = {"rid": args.rid, "mode": args.mode, "profile": args.window, "exit": start("window")}
        cell["stockWindow"] = {"skipped": SKIPPED[args.window]} if args.window in SKIPPED else {"exit": start(STOCK_WINDOW)}
        write_json(work / "evidence/cell.json", cell)
        return

    report, exit_code, verify = headless_run(args, command, "headless", work, manifest, image, digest)
    cell, stock_negatives = {"rid": args.rid, "mode": args.mode, "exit": exit_code}, {}
    if (args.rid, args.mode) not in STOCK_GAPS:
        stock, cell["stockExit"], verify_stock = headless_run(args, command, "stock", work, manifest, image, digest)
        stock_negatives = wrong_stock_defaults(stock, verify_stock, args.rid)
    substituted = substituted_image(publish, work / "substituted-publish", args.rid, digest, notices_digest)
    missing = missing_witness(report, verify)
    wrong, wrong_exit = launch(command, "wrong-provider", version, work, env)
    write_json(work / "evidence/cell.json", {**cell, "negative": {"substitutedImage": substituted, "missingWitness": missing,
               "wrongProvider": wrong_provider(wrong, wrong_exit, args.rid), **stock_negatives}})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("mode", choices=("jit", "aot"))
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--sdk-version")
    parser.add_argument("--refusals", help="Feed manifest SHA-256 for isolated refusal processes")
    parser.add_argument("--window", choices=PROFILES)
    parser.add_argument("--publish-only", action="store_true")
    args = parser.parse_args()
    if args.refusals is not None and (args.mode != "jit" or args.rid not in CASES or args.window
                                     or not re.fullmatch("[0-9a-f]{64}", args.refusals)):
        parser.error("Refusal checks require an authenticated Windows or Linux x64 JIT publish")
    if args.publish_only and not args.window:
        parser.error("--publish-only requires a window profile")
    try:
        run_cell(args)
    except CellRefusal as error:
        refusal = error
    except (AttributeError, BadZipFile, KeyError, OSError, TypeError, ValueError, subprocess.SubprocessError) as error:
        refusal = CellRefusal("CELL_INPUT", detail=str(error))
    else:
        result = {"rid": args.rid, "mode": args.mode, "result": "published" if args.publish_only else "pass"}
        if args.window:
            result["profile"] = args.window
        print(json.dumps(result))
        return 0
    print(json.dumps({**refusal.record(), "rid": args.rid, "mode": args.mode}), file=sys.stderr)
    return 22


if __name__ == "__main__":
    sys.exit(main())
