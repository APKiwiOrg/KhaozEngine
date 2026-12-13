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

from packed_gpu_assets import (CellRefusal, LIBRARIES, NATIVE, NOTICE_FILE, check_restore_origin, read_feed, read_json,
                               require, resolve_assets, write_restore_config)
from packed_gpu_receipt import (APP, check_managed_publish, check_native_publish, check_success, check_windows_loader,
                                missing_witness, provider_for, substituted_image, validation_requested, wrong_provider)
from packed_gpu_window import PROFILES, check_window_receipt, read_window_receipt
from packed_gpu_window_launch import window_launch_env

ROOT = Path(__file__).resolve().parents[1]
SMOKE = ROOT / "native/gpu-smoke"
SYSTEM_ENV = ("SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "COMSPEC", "OS", "PROCESSOR_ARCHITECTURE")
GPU_ENV = ("MTL_DEBUG_LAYER", "KE_METAL_VALIDATION", "KE_VULKAN_VALIDATION", "KE_VULKAN_DEVICE",
           "VK_DRIVER_FILES", "VK_LAYER_PATH")


def process_env(keys):
    return {key: os.environ[key] for key in keys if key in os.environ}


def workspace(work, feed):
    require(not work.is_relative_to(ROOT) and not work.is_relative_to(feed),
            "WORKSPACE_PATH", path=str(work))
    work.mkdir(mode=0o700, parents=True, exist_ok=True)
    require(not any(work.iterdir()), "WORKSPACE_NOT_EMPTY", path=str(work))
    for name in ("sdk-home", "cache", "http-cache", "temp", "player-home", "player-cwd", "empty-path", "evidence"):
        (work / name).mkdir(mode=0o700)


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
        for folder, name in (("managed-shared", "WindowCapture.cs"), ("managed-metal", "CocoaOwnerClose.cs")):
            shutil.copyfile(probes / folder / name, shared / name)
    (sources / "global.json").write_text(json.dumps({"sdk": {"version": sdk_version, "rollForward": "disable"}}),
                                         encoding="utf-8")
    config = sources / "NuGet.Config"
    write_restore_config(config, feed)
    return project, config


def sdk_environment(work):
    home = str(work / "sdk-home")
    temporary = str(work / "temp")
    return {**process_env((*SYSTEM_ENV, "PATH", "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "LOCALAPPDATA",
                           "PATHEXT", "DEVELOPER_DIR", "SDKROOT", "LANG", "SSL_CERT_FILE", "SSL_CERT_DIR")),
            "HOME": home, "USERPROFILE": home, "APPDATA": home, "LOCALAPPDATA": home, "DOTNET_CLI_HOME": home,
            "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0",
            "MSBUILDDISABLENODEREUSE": "1", "NUGET_PACKAGES": str(work / "cache"),
            "NUGET_HTTP_CACHE_PATH": str(work / "http-cache"), "NUGET_PLUGINS_CACHE_PATH": str(work / "temp"),
            "TMP": temporary, "TEMP": temporary, "TMPDIR": temporary}


def find_sdk(dotnet, version, work):
    if version is None:
        lines = subprocess.check_output([dotnet, "--list-sdks"], env=sdk_environment(work), text=True).splitlines()
        available = [line.split()[0] for line in lines if line.startswith("10.0.")]
        require(available, "SDK_VERSION", installed=lines)
        version = max(available, key=lambda item: tuple(map(int, item.split("."))))
    require(re.fullmatch(r"10\.0\.\d+", version), "SDK_VERSION", version=version)
    return version


def sdk_run(dotnet, args, project, work, phase):
    log = work / "evidence" / f"{phase}.log"
    with log.open("w", encoding="utf-8") as output:
        output.write(subprocess.list2cmdline([str(dotnet), *map(str, args)]) + "\n")
        output.flush()
        result = subprocess.run([dotnet, *args], cwd=project.parent, env=sdk_environment(work),
                                stdout=output, stderr=subprocess.STDOUT, timeout=1800)
    require(result.returncode == 0, f"{phase.upper()}_EXIT", actual=result.returncode, log=str(log))


def build_cell(args, work, feed, manifest, packages, digest, dotnet):
    project, config = prepare_project(work, feed, find_sdk(dotnet, args.sdk_version, work), args.window)
    jit = args.mode == "jit"
    common = [project, "-r", args.rid, "-p:Configuration=Release", f"-p:PublishAot={str(not jit).lower()}",
              f"-p:SelfContained={str(not jit).lower()}", f"-p:UseAppHost={str(not jit).lower()}",
              "-p:KhaozPackedGpuSmoke=true", f"-p:KhaozQualificationVersion={manifest['version']}",
              "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
              "-p:DisableImplicitNuGetFallbackFolder=true"]
    if args.window:
        common.append("-p:KhaozPackedGpuWindow=true")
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


def player_launch_env(work, rid):
    pin, _, _, _, _ = provider_for(rid)
    temporary = str(work / "temp")
    runtime_path = Path(os.environ["SYSTEMROOT"]) / "System32" if os.name == "nt" else work / "empty-path"
    home = str(work / "player-home")
    return {**process_env((*SYSTEM_ENV, *GPU_ENV)), "PATH": str(runtime_path),
            "HOME": home, "USERPROFILE": home, "APPDATA": home, "LOCALAPPDATA": home,
            "TMP": temporary, "TEMP": temporary, "TMPDIR": temporary, "KE_GRAPHICS_BACKEND": pin}


def launch(command, scenario, version, work, env):
    output = work / "evidence" / f"{scenario}.json"
    log = work / "evidence" / f"{scenario}.log"
    with log.open("w", encoding="utf-8") as stream:
        result = subprocess.run([*command, scenario, version, output], cwd=work / "player-cwd", env=env,
                                stdout=stream, stderr=subprocess.STDOUT, timeout=180)
    if scenario == "window":
        return read_window_receipt(output, result.returncode, log), result.returncode
    require(output.is_file(), "PLAYER_RECEIPT", scenario=scenario, exit=result.returncode, log=str(log))
    return read_json(output), result.returncode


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
    if profile:
        if args.publish_only:
            write_json(work / "evidence/cell.json", {"rid": args.rid, "mode": args.mode, "profile": args.window,
                       "result": "published", "command": list(map(str, command)), "native": str(image),
                       "nativeSha256": digest, "noticesSha256": notices_digest})
            return
        session, images = window_launch_env(profile, env, os.environ)
        write_json(work / "evidence/window-profile.json", {"profile": args.window, "session": session, "vulkan": images})
        report, exit_code = launch(command, "window", version, work, env)
        check_window_receipt(report, exit_code, profile, session, images, version, manifest["abi"], image, digest,
                             work / "evidence/window.log")
        write_json(work / "evidence/cell.json", {"rid": args.rid, "mode": args.mode, "profile": args.window, "exit": exit_code})
        return

    requested = validation_requested(args.rid, env)
    report, exit_code = launch(command, "headless", version, work, env)

    def verify(receipt):
        check_success(receipt, exit_code, args.rid, args.mode, version, manifest["abi"], image, digest, requested)

    verify(report)
    if args.rid == "win-x64":
        check_windows_loader(report["packed"]["windowsVulkan"], Path(os.environ["SYSTEMROOT"]) / "System32",
                             os.environ.get("KE_PACKED_WINDOWS_PROFILE"), requested)
    substituted = substituted_image(publish, work / "substituted-publish", args.rid, digest, notices_digest)
    missing = missing_witness(report, verify)
    wrong, wrong_exit = launch(command, "wrong-provider", version, work, env)
    write_json(work / "evidence/cell.json", {"rid": args.rid, "mode": args.mode, "exit": exit_code,
               "negative": {"substitutedImage": substituted, "missingWitness": missing,
                            "wrongProvider": wrong_provider(wrong, wrong_exit, args.rid)}})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("mode", choices=("jit", "aot"))
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--sdk-version")
    parser.add_argument("--window", choices=PROFILES)
    parser.add_argument("--publish-only", action="store_true")
    args = parser.parse_args()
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
