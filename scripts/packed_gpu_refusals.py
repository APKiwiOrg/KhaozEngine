"""Run and verify isolated JIT startup refusals against the qualified desktop feed."""

import json
import os
from pathlib import Path
import re
import subprocess
from uuid import uuid4

from packed_gpu_assets import CellRefusal, read_json, require, sha256
from packed_gpu_receipt import APP, check_provider, check_stage
from packed_gpu_startup import (MACHINE_FAMILY, STATE_FAMILY, missing_present_queue, valid_rejected_candidates,
                                vulkan_report)
import packed_gpu_window
from packed_gpu_window import PROFILES, WINDOW_HOSTS
from packed_gpu_window_launch import configure_linux_session, manifest_image

HEADLESS = "presentation-headless"
PRESENTATION = "presentation-refused"
MISSING_DRIVER = ("missing-driver", "missing-driver-window")
LINUX_REFUSALS = ("missing-loader", *MISSING_DRIVER, "unsupported-device")
LINUX_HOST = (*LINUX_REFUSALS, HEADLESS, PRESENTATION)
CASES = {"linux-x64": (*LINUX_REFUSALS, "unsupported-rid", PRESENTATION),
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
            and item["exit"] == (0 if scenario in ("warp", HEADLESS) else 2), "PROBE_PROCESS")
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


def linux_processes(directory, scenario, session, identity, raw):
    # Alpine runs in a separate PID namespace.
    host = {scenario: raw}
    for previous in LINUX_HOST[:LINUX_HOST.index(scenario)]:
        host[previous] = check_process(directory, previous, session, identity, "linux-x64")
    require(len({item["process"] for item in host.values()}) == len(host), "PROBE_PROCESS_REUSED", scenario=scenario)
    return host


def check_presentation(headless, window, session, identity):
    profile = session.get("presentation")
    require(isinstance(profile, dict) and headless.get("presentation") == window.get("presentation") == profile
            and profile.get("denyPresent") == "1"
            and profile.get("provider") == WINDOW_HOSTS[packed_gpu_window.STOCK_HOST]
            and profile.get("sessionType") == "x11" and re.fullmatch(r":\d+(?:\.\d+)?", profile.get("display") or "")
            and all(re.fullmatch("[a-f0-9]{64}", profile.get(k) or "")
                    for k in ("loaderSha256", "driverSha256", "icdSha256"))
            and headless["loader"] == window["loader"] and headless["icd"] == window["icd"]
            and Path(window["loader"] or "").name == "libkhaoz_gpu_wait_fixture.so"
            and re.fullmatch(r"lvp_icd[^/]*\.json", Path(window["icd"] or "").name), "PRESENTATION_PROFILE")
    report = headless["report"]
    require(headless["warp"] is None and report["runtimeMode"] == "JIT"
            and headless["image"] == window["image"], "PRESENTATION_RUNTIME")
    try:
        started = vulkan_report(report, "started")
        adapter = started["adapter"]
        cause = missing_present_queue(report, window["report"], adapter["name"])
    except (ValueError, TypeError, KeyError, AttributeError) as error:
        raise CellRefusal("PRESENTATION_REFUSAL") from error
    require(adapter["nativeBackend"] == "VulkanNative" and adapter["software"] is True
            and "llvmpipe" in adapter["name"].lower() and adapter["vulkan"]["adapterKey"].startswith("uuid:")
            and adapter["vulkan"]["driver"] and adapter["vulkan"]["presentation"] is None, "PRESENTATION_ADAPTER")
    check_provider(report, "linux-x64")
    validation = started.get("validation")
    require(isinstance(validation, dict) and validation.get("apiRequested") is False
            and validation.get("apiArmed") is False, "VALIDATION_PROFILE")
    require(validation.get("requestedMode") == validation.get("observedMode") == "Off", "VALIDATION_MODE")
    require(type(validation.get("errorCount")) is int and validation["errorCount"] == 0, "VALIDATION_ERRORS")
    check_stage(started, "linux-x64", identity["package"]["version"], identity["abi"],
                Path(headless["image"]["path"]), identity["libraries"]["linux-x64"]["sha256"])
    return dict(device=adapter["name"], driver=adapter["vulkan"]["driver"], adapter_key=adapter["vulkan"]["adapterKey"],
                headless_process=headless["process"], headless_sha256=session["processes"][HEADLESS]["sha256"],
                profile=profile, window_kind=cause["windowKind"], required_extension=cause["requiredExtension"],
                rejected=cause["candidateNames"], reasons=cause["candidateRejections"],
                window_refusals=cause["candidateWindowRefusals"])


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
        cause = vulkan_report(report, "refusal")
    except (ValueError, KeyError, TypeError) as error:
        raise CellRefusal("PROBE_OUTCOME") from error
    reason = cause["reason"]
    unsupported = cause["family"] == MACHINE_FAMILY
    state = cause["family"] == STATE_FAMILY
    result = dict(session=session["id"], refusal=reason, process=raw["process"],
                  receipt_sha256=session["processes"][scenario]["sha256"])
    if runtime == "linux-x64":
        host = linux_processes(directory, scenario, session, identity, raw)
        if scenario == PRESENTATION:
            return result | check_presentation(host[HEADLESS], raw, session, identity)
    if scenario == "d3d11-only":
        result["device"] = check_windows(raw, directory, session, identity)
        result["gap"] = "WARP succeeded in the same system discovery session. No Vulkan device opened."
        result["warp_sha256"] = session["processes"]["warp"]["sha256"]
    if scenario == "unsupported-rid":
        for row, family, expected in ((cause, MACHINE_FAMILY, "NativeLibraryUnavailable"),
                                      (cause["cause"], "NativeLibraryUnavailableException", "UnsupportedRid")):
            require(row["family"] == family and row["reason"] == expected and row["runtimeIdentifier"] == runtime
                    and row["actualAbi"] is None and row["expectedAbi"] == identity["abi"], "PROBE_RID")
        result["cause"] = "UnsupportedRid"
    elif scenario == "unsupported-device" or (scenario == "d3d11-only" and reason in ("EligibleDeviceMissing", "DriverTooOld")):
        require(state and (reason == "EligibleDeviceMissing" or scenario == "d3d11-only") and valid_rejected_candidates(cause),
                "PROBE_ADAPTERS")
        names, rejections = cause["candidateNames"], cause["candidateRejections"]
        if scenario == "unsupported-device":
            require(Path(raw.get("loader") or "").name == "libkhaoz_gpu_wait_fixture.so"
                    and any("llvmpipe" in name.lower() for name in names), "PROBE_ADAPTERS")
        result.update(rejected=names, reasons=rejections)
    elif scenario == "d3d11-only" and state and reason == "DriverMissing":
        require(type(cause["physicalDeviceCount"]) is int and cause["physicalDeviceCount"] == 0, "PROBE_COUNT")
        result["physical_devices"] = 0
    else:
        require(unsupported and reason == "DriverMissing" and cause["probe"] == "GpuBackendSelector.IsBackendSupported"
                and cause["missingRequirement"] and cause["driverPackage"] is cause["loaderExceptionType"] is None,
                "PROBE_REQUIREMENT")
        missing_loader = (raw["missingLoader"] is True and raw["missingDriver"] is False
                          and cause["missingRequirement"] == raw.get("loaderRequirement"))
        missing_driver = (raw["missingDriver"] is True and raw["missingLoader"] is False
                          and cause["missingRequirement"] == "A compatible Vulkan driver")
        if scenario == "missing-loader":
            require(missing_loader and Path(raw.get("loader") or "").name == "absent-loader", "PROBE_LOADER")
        elif scenario in MISSING_DRIVER:
            require(missing_driver and raw["loader"] is None and Path(raw.get("icd") or "").name == "absent-icd.json", "PROBE_DRIVER")
        else:
            require(missing_driver or missing_loader, "PROBE_REQUIREMENT")
        result.update(requirement=cause["missingRequirement"], probe=cause["probe"])
    return result


def private_lavapipe_icd(work, manifest, listing):
    document = read_json(manifest)
    library = document["ICD"]["library_path"]
    files = [Path(line) for line in listing.read_text(encoding="utf-8").splitlines()]
    drivers = [path for path in files if path.name == "libvulkan_lvp.so"]
    require(manifest in files and len(drivers) == 1 and drivers[0].is_absolute() and drivers[0].is_file()
            and library in (drivers[0].name, str(drivers[0])), "VULKAN_PROFILE", manifest=str(manifest), library=library)
    document["ICD"]["library_path"] = str(drivers[0])
    private = work / "lvp_icd.json"
    with private.open("x", encoding="utf-8") as output:
        json.dump(document, output)
    return private


def stock_window(env, upstream):
    session = {}
    configure_linux_session(PROFILES["linux-x64-x11"], env, upstream, session)
    env["KE_WINDOW_PROVIDER"] = WINDOW_HOSTS[packed_gpu_window.STOCK_HOST]
    return session["display"]


def presentation_environment(env, upstream):
    display = stock_window(env, upstream)
    driver = manifest_image(Path(env["VK_DRIVER_FILES"]), "ICD")
    env.update(KE_GPU_FIXTURE_NO_PRESENT_QUEUE="1", KE_PACKED_WINDOW_DRIVER=driver["path"])
    return dict(display=display, sessionType="x11", provider=env["KE_WINDOW_PROVIDER"], denyPresent="1",
                loaderSha256=sha256(Path(env["KHAOZ_NATIVE_VULKAN_LOADER"])),
                icdSha256=sha256(Path(env["VK_DRIVER_FILES"])), driverSha256=driver["sha256"])


def launch_probes(work, command, env, manifest_path, manifest, rid, image):
    directory = work / "evidence"
    package, = [p for p in manifest["packages"] if p["id"] == "KhaozEngine.Native"]
    session = dict(id=uuid4().hex, rid=rid, image=sha256(image), processes={},
                   package={key: package[key] for key in ("id", "version", "sha256")})
    digest = sha256(manifest_path)
    base = dict(env, KE_PACKED_SESSION=session["id"], KE_PACKED_MANIFEST=digest, KE_VULKAN_VALIDATION="off")
    for key in ("VK_DRIVER_FILES", "VK_LAYER_PATH", "KE_VULKAN_DEVICE"):
        base.pop(key, None)
    if rid == "linux-x64":
        icd = private_lavapipe_icd(work, Path(env["VK_DRIVER_FILES"]), Path(os.environ["KE_PACKED_LAVAPIPE_FILES"]))
    scenarios = ("warp", *CASES[rid]) if rid == "win-x64" else (*LINUX_HOST, "unsupported-rid")
    for scenario in scenarios:
        profile = base.copy()
        output = directory / f"{scenario}.json"
        args = [*command, "probe", scenario, manifest["version"], output]
        if scenario == "warp":
            profile.update(KE_GRAPHICS_BACKEND="direct3d11-native", KE_D3D11_ADAPTER="warp")
        elif scenario == "missing-loader":
            profile["KHAOZ_NATIVE_VULKAN_LOADER"] = str(work / "absent-loader")
        elif scenario in MISSING_DRIVER:
            profile["VK_DRIVER_FILES"] = str(work / "absent-icd.json")
            if scenario == "missing-driver-window":
                stock_window(profile, os.environ)
        elif scenario in ("unsupported-device", HEADLESS, PRESENTATION):
            profile.update(KHAOZ_NATIVE_VULKAN_LOADER=os.environ["KE_REJECTION_FIXTURE"], VK_DRIVER_FILES=str(icd))
            if scenario in (HEADLESS, PRESENTATION):
                session["presentation"] = presentation_environment(profile, os.environ)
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
