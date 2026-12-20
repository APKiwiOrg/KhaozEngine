"""Run and verify isolated JIT startup refusals against the qualified desktop feed."""

import json
import os
from pathlib import Path
import re
import runpy
import subprocess
from uuid import uuid4

from packed_gpu_assets import CellRefusal, read_json, require, sha256
from packed_gpu_receipt import APP

STARTUP = runpy.run_path(str(Path(__file__).resolve().parents[1] / "native/gpu-smoke/startup/check-hosted-startup.py"))
CASES = {"linux-x64": ("missing-loader", "missing-driver", "unsupported-device", "unsupported-rid"),
         "win-x64": ("d3d11-only",)}


def check_process(directory, scenario, session, identity, rid):
    path = directory / f"{scenario}.json"
    require(path.is_file(), "MISSING_PROBE", scenario=scenario)
    raw = read_json(path)
    item = session["processes"].get(scenario, {})
    require(raw["scenario"] == scenario and raw["session"] == session["id"] and re.fullmatch("[a-f0-9]{32}", session["id"])
            and raw["manifest"] == identity["manifest_sha256"] and raw["version"] == identity["package"]["version"]
            and raw["rid"] == rid and type(raw["process"]) is int and raw["process"] > 0, "PROBE_SESSION")
    require(item.get("sha256") == sha256(path) and type(item.get("exit")) is int
            and item["exit"] == (0 if scenario == "warp" else 2), "PROBE_PROCESS")
    if scenario == "unsupported-rid":
        require(raw["image"] is None, "PROBE_UNSUPPORTED_IMAGE")
    else:
        image = raw["image"]
        require(image["runtimeIdentifier"] == rid and image["actualAbi"] == image["expectedAbi"] == identity["abi"]
                and image["sha256"] == identity["libraries"][rid]["sha256"], "PROBE_RUNTIME")
    return raw


def check_windows(raw, directory, session, identity):
    warp = check_process(directory, "warp", session, identity, "win-x64")
    require(warp["process"] != raw["process"] and warp["report"] is None
            and warp["warp"]["software"] is True and warp["warp"]["adapter"].strip()
            and all(p["loader"] is None and p["icd"] is None for p in (raw, warp)), "WARP_CONTROL")
    return warp["warp"]["adapter"]


def refusal(directory, scenario, identity):
    path = directory / "session.json"
    require(path.is_file(), "MISSING_SESSION")
    session = read_json(path)
    rid = "win-x64" if scenario == "d3d11-only" else "linux-x64"
    require(session["rid"] == rid and session["package"] == identity["package"]
            and session["image"] == identity["libraries"][rid]["sha256"], "PROBE_PACKAGE")
    runtime = "linux-musl-x64" if scenario == "unsupported-rid" else rid
    raw = check_process(directory, scenario, session, identity, runtime)
    report = raw["report"]
    require(raw["warp"] is None and report["runtimeMode"] == "JIT", "PROBE_FALLBACK")
    try:
        cause = STARTUP["vulkan_report"](report, "refusal")
    except (ValueError, KeyError, TypeError) as error:
        raise CellRefusal("PROBE_OUTCOME") from error
    reason = cause["reason"]
    unsupported = cause["family"] == STARTUP["MACHINE_FAMILY"]
    state = cause["family"] == STARTUP["STATE_FAMILY"]
    result = dict(session=session["id"], refusal=reason, process=raw["process"],
                  receipt_sha256=session["processes"][scenario]["sha256"])
    if scenario == "d3d11-only":
        result["device"] = check_windows(raw, directory, session, identity)
        result["gap"] = "WARP succeeded in the same system discovery session. No Vulkan device opened."
        result["warp_sha256"] = session["processes"]["warp"]["sha256"]
    if scenario == "unsupported-rid":
        for row, family, expected in ((cause, STARTUP["MACHINE_FAMILY"], "NativeLibraryUnavailable"),
                                      (cause["cause"], "NativeLibraryUnavailableException", "UnsupportedRid")):
            require(row["family"] == family and row["reason"] == expected and row["runtimeIdentifier"] == runtime
                    and row["actualAbi"] is None and row["expectedAbi"] == identity["abi"], "PROBE_RID")
        result["cause"] = "UnsupportedRid"
    elif scenario == "unsupported-device" or (scenario == "d3d11-only" and reason == "EligibleDeviceMissing"):
        names, rejections = cause.get("candidateNames"), cause.get("candidateRejections")
        require(state and reason == "EligibleDeviceMissing" and type(cause.get("candidateCount")) is int
                and isinstance(names, list) and isinstance(rejections, list)
                and len(names) == len(rejections) == cause["candidateCount"] > 0
                and all(isinstance(value, str) and value.strip() for value in [*names, *rejections]), "PROBE_ADAPTERS")
        if scenario == "unsupported-device":
            require(Path(raw.get("loader") or "").name == "libkhaoz_gpu_wait_fixture.so"
                    and any("llvmpipe" in name.lower() for name in names), "PROBE_ADAPTERS")
        result.update(rejected=names, reasons=rejections)
    elif scenario == "d3d11-only" and reason == "PhysicalDevicesMissing":
        require(state and type(cause["physicalDeviceCount"]) is int and cause["physicalDeviceCount"] == 0, "PROBE_COUNT")
        result["physical_devices"] = 0
    else:
        require(unsupported and reason == "MachineUnsupported" and cause["probe"] == "GpuBackendSelector.IsBackendSupported"
                and cause["missingRequirement"] and cause["driverPackage"] is cause["loaderExceptionType"] is None,
                "PROBE_REQUIREMENT")
        missing_loader = (raw["missingLoader"] is True and raw["missingDriver"] is False
                          and cause["missingRequirement"] == raw.get("loaderRequirement"))
        missing_driver = (raw["missingDriver"] is True and raw["missingLoader"] is False
                          and cause["missingRequirement"] == "A compatible Vulkan driver")
        if scenario == "missing-loader":
            require(missing_loader and Path(raw.get("loader") or "").name == "absent-loader", "PROBE_LOADER")
        elif scenario == "missing-driver":
            require(missing_driver and raw["loader"] is None and Path(raw.get("icd") or "").name == "absent-icd.json", "PROBE_DRIVER")
        else:
            require(missing_driver or missing_loader, "PROBE_REQUIREMENT")
        result.update(requirement=cause["missingRequirement"], probe=cause["probe"])
    return result


def launch_probes(work, command, env, manifest_path, manifest, rid, image):
    directory = work / "evidence"
    package, = [p for p in manifest["packages"] if p["id"] == "KhaozEngine.Native"]
    session = dict(id=uuid4().hex, rid=rid, image=sha256(image), processes={},
                   package={key: package[key] for key in ("id", "version", "sha256")})
    digest = sha256(manifest_path)
    base = dict(env, KE_PACKED_SESSION=session["id"], KE_PACKED_MANIFEST=digest, KE_VULKAN_VALIDATION="off")
    for key in ("VK_DRIVER_FILES", "VK_LAYER_PATH", "KE_VULKAN_DEVICE"):
        base.pop(key, None)
    for scenario in (("warp", *CASES[rid]) if rid == "win-x64" else CASES[rid]):
        profile = base.copy()
        output = directory / f"{scenario}.json"
        args = [*command, "probe", scenario, manifest["version"], output]
        if scenario == "warp":
            profile.update(KE_GRAPHICS_BACKEND="direct3d11-native", KE_D3D11_ADAPTER="warp")
        elif scenario == "missing-loader":
            profile["KHAOZ_NATIVE_VULKAN_LOADER"] = str(work / "absent-loader")
        elif scenario == "missing-driver":
            profile["VK_DRIVER_FILES"] = str(work / "absent-icd.json")
        elif scenario == "unsupported-device":
            profile.update(KHAOZ_NATIVE_VULKAN_LOADER=os.environ["KE_REJECTION_FIXTURE"],
                           VK_DRIVER_FILES=os.environ["VK_DRIVER_FILES"])
        elif scenario == "unsupported-rid":
            args = ["docker", "run", "--rm", "--network=none", "--user", f"{os.getuid()}:{os.getgid()}",
                    "-v", f"{work / 'publish'}:/app:ro", "-v", f"{directory}:/out",
                    "-e", f"KE_PACKED_SESSION={session['id']}", "-e", f"KE_PACKED_MANIFEST={digest}",
                    "-e", "KE_GRAPHICS_BACKEND=vulkan-native", "-e", "KE_VULKAN_VALIDATION=off",
                    os.environ["KE_MUSL_IMAGE"], "dotnet", f"/app/{APP}.dll", "probe", scenario,
                    manifest["version"], f"/out/{output.name}"]
            profile = None
        child = subprocess.run(args, cwd=work / "player-cwd", env=profile, timeout=180)
        require(output.is_file(), "MISSING_PROBE", scenario=scenario)
        session["processes"][scenario] = dict(exit=child.returncode, sha256=sha256(output))
    (directory / "session.json").write_text(json.dumps(session), encoding="utf-8")
    identity = dict(package=session["package"], libraries={rid: dict(sha256=session["image"])},
                    abi=manifest["abi"], manifest_sha256=digest)
    for scenario in CASES[rid]:
        refusal(directory, scenario, identity)
