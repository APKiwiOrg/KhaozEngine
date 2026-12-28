"""Check the published bytes, GPU witnesses and negative cell outcomes."""

from copy import deepcopy
from pathlib import Path
import shutil

from packed_gpu_assets import CellRefusal, LIBRARIES, NOTICE_FILE, check_hash, contained_file, read_json, require

APP = "KhaozEngine.Gpu.Qualification"
# Headless cells built without the stock scenario, with the reason the gate reports for them.
STOCK_GAPS = {("win-x64", "aot"): "The stock start is unqualified under NativeAOT on Windows. Direct3D 11 is reachable there and six "
                                  "Vortice generics are not trim safe, until Task 11 removes the package."}


def provider_for(rid):
    if rid == "osx-arm64":
        return "metal-native", "MetalNative", "Metal", "CppMetalProvider", "CppMetalDevice"
    return "vulkan-native", "VulkanNative", "Vulkan", "CppVulkanProvider", "CppGpuDevice"


def validation_requested(rid, env):
    if rid == "osx-arm64":
        return env.get("KE_METAL_VALIDATION") == "on" or env.get("MTL_DEBUG_LAYER") == "1"
    return env.get("KE_VULKAN_VALIDATION", "").strip().lower() in {"1", "true", "yes", "on", "strict", "sync"}


def check_native_publish(publish, rid, digest, notices_digest):
    name = LIBRARIES[rid]
    actual = [path.relative_to(publish).as_posix() for path in publish.rglob(name)]
    require(len(actual) == 1 and actual[0] in (name, f"runtimes/{rid}/native/{name}"),
            "NATIVE_PATH", rid=rid, actual=actual)
    image = contained_file(publish, actual[0])
    check_hash(image, digest, "NATIVE_HASH")
    check_hash(contained_file(image.parent, NOTICE_FILE), notices_digest, "NOTICE_HASH")
    return image


def check_managed_publish(publish, resolved):
    for package, paths in resolved.items():
        if not package.lower().startswith("khaozengine."):
            continue
        for member, asset in paths.items():
            if asset["publish"] and member.startswith("lib/") and member.endswith(".dll"):
                path = contained_file(publish, Path(member).name)
                check_hash(path, asset["sha256"], "MANAGED_HASH")


def check_provider(report, rid, *, window=False, stock=False):
    """A pinned start names its variable. A stock one has none and shows what the engine picks and registers itself."""
    pin, backend, api, provider, device = provider_for(rid)
    if window:
        device = {"Metal": "CppMetalWindowDevice", "Vulkan": "CppGpuWindowDevice"}[api]
    started = report.get("started") or {}
    expected = {
        "pin": None if stock else pin, "backend": backend,
        "selectionSource": "OsProbe" if stock else "EnvironmentOverride",
        "provider": f"KhaozEngine.Gpu.{api}.Internal.Cpp.{provider}",
        "device": f"KhaozEngine.Gpu.{api}.Internal.Cpp.{device}",
    }
    actual = {
        "pin": report.get("pin"), "backend": report.get("backend"), "selectionSource": started.get("selectionSource"),
        "provider": (started.get("provider") or {}).get("type"), "device": (started.get("device") or {}).get("type"),
    }
    require(actual == expected, "STOCK_DEFAULT" if stock else "WRONG_PROVIDER", expected=expected, actual=actual)
    return started


def check_success(report, exit_code, rid, mode, version, abi, image, digest, validation_requested, *, stock=False):
    started = check_startup(report, exit_code, rid, stock=stock)
    require(report.get("refusal") is None and started["windowKind"] is None and started["windowingAssembly"] is None,
            "STARTUP_PROFILE", rid=rid)
    runtime = check_runtime(report, rid, mode, version)
    check_stage(started, rid, version, abi, image, digest)
    check_features(started, runtime.get("gpu"), rid, validation_requested)


def player_account(report):
    """What the player recorded about a start that failed, so that the refusal of the cell names it."""
    started, window = report.get("started") or {}, (report.get("packed") or {}).get("window") or {}
    account = {"refusal": report.get("refusal"), "host": window.get("windowHost"), "route": window.get("windowRoute"),
               "failure": window.get("failure"), "closeFailure": window.get("closeFailure"),
               "provider": (started.get("provider") or {}).get("type"), "device": (started.get("device") or {}).get("type")}
    return {name: value for name, value in account.items() if value is not None}


def check_startup(report, exit_code, rid, *, window=False, stock=False):
    require(exit_code == 0, "PLAYER_EXIT", actual=exit_code, **player_account(report))
    require(report.get("schema") == 1, "RECEIPT_SCHEMA", actual=report.get("schema"))
    return check_provider(report, rid, window=window, stock=stock)


def check_runtime(report, rid, mode, version):
    runtime = report["packed"]
    architecture = {"arm64": "Arm64", "x64": "X64"}[rid.rsplit("-", 1)[1]]
    runtime_mode = "JIT" if mode == "jit" else "NativeAOT"
    require(report["runtimeMode"] == runtime_mode and runtime["dynamicCodeSupported"] is (mode == "jit")
            and runtime["architecture"] == architecture and runtime["disposed"] is True and runtime["os"],
            "PLAYER_MODE", expected=runtime_mode, architecture=architecture, actual=report["runtimeMode"],
            actual_architecture=runtime["architecture"])
    require(runtime["packageVersion"] == version, "PACKAGE_VERSION", expected=version, actual=runtime["packageVersion"])
    return runtime


def check_stage(started, rid, version, abi, image, digest, *, window=False):
    check_assemblies(started, rid, version, window=window)
    native = started["nativeModule"]
    require(Path(native["path"]) == image, "NATIVE_PATH", expected=str(image), actual=native["path"])
    require(native["sha256"] == digest, "NATIVE_HASH", path=native["path"], expected=digest, actual=native["sha256"])
    require(native["runtimeIdentifier"] == rid and native["actualAbi"] == native["expectedAbi"] == abi,
            "NATIVE_IDENTITY", expected_abi=abi, expected_rid=rid, actual=native)


def check_assemblies(started, rid, version, *, window=False):
    _, _, api, _, _ = provider_for(rid)
    expected = {
        "provider": f"KhaozEngine.Gpu.{api}", "device": f"KhaozEngine.Gpu.{api}",
        "gpuAssembly": "KhaozEngine.Gpu", "nativeAssembly": "KhaozEngine.Native",
        "qualificationAssembly": APP,
    }
    if window:
        expected["windowingAssembly"] = "KhaozEngine.Windowing"
    for key, name in expected.items():
        identity = (started.get(key) or {}).get("assembly") or ""
        prefix = f"{name}, Version={version}.0," if key != "qualificationAssembly" else f"{name},"
        require(identity.startswith(prefix), "ASSEMBLY_IDENTITY", assembly=key, expected=prefix, actual=identity)


def check_windows_loader(witness, system, profile, validation):
    loader = system.resolve() / "vulkan-1.dll"
    require(witness and Path(witness["loader"]["path"]) == loader, "VULKAN_LOADER", expected=str(loader), actual=witness)
    check_hash(loader, witness["loader"]["sha256"], "VULKAN_LOADER_HASH")
    require((witness["validation"] is not None) is validation, "VULKAN_PROFILE", validation=validation)
    if profile:
        expected = read_json(Path(profile))
        roles = ("loader", "driver", "validation") if validation else ("loader", "driver")
        for role in roles:
            require(witness[role] is not None and witness[role]["sha256"] == expected[role],
                    "VULKAN_PROFILE", role=role, expected=expected[role], actual=witness[role])


def check_features(started, gpu, rid, validation_requested):
    _, backend, _, _, _ = provider_for(rid)
    adapter = started["adapter"]
    require(adapter["nativeBackend"] == backend and adapter["name"] and adapter["completionFences"] is True
            and adapter["compute"] is True and isinstance(adapter["timestamps"], bool)
            and adapter["nativeFormatMasks"]["colorAttachments"] >= 0 and adapter["maxColorAttachments"] > 0,
            "ADAPTER_CAPABILITIES", backend=backend, adapter=adapter)
    validation = started["validation"]
    require(validation["apiRequested"] is validation_requested and validation["apiArmed"] is validation_requested
            and validation["errorCount"] == (None if rid == "osx-arm64" else 0),
            "VALIDATION_PROFILE", requested=validation_requested, actual=validation)
    if rid == "osx-arm64":
        require((gpu or {}).get("metalAppleFamily", 0) > 0 and validation["deviceClass"],
                "ADAPTER_IDENTITY", adapter=adapter["name"])
    else:
        vulkan = adapter["vulkan"]
        require(adapter["software"] is True and "llvmpipe" in adapter["name"].lower()
                and vulkan["adapterKey"].startswith("uuid:") and vulkan["driver"],
                "ADAPTER_IDENTITY", adapter=adapter["name"], vulkan=vulkan)
    require(gpu is not None, "FEATURE_WITNESS", feature="gpu")
    require(gpu.get("draw") == {"program": "scaledCopy", "completed": True, "pixels": 16, "rgba8": [0, 255, 0, 255]},
            "FEATURE_WITNESS", feature="draw", actual=gpu.get("draw"))
    require(gpu.get("compute") == {"program": "packed-compute", "completed": True, "value": 17},
            "FEATURE_WITNESS", feature="compute", actual=gpu.get("compute"))
    unsupported = None if adapter["timestamps"] else {
        "family": "GpuTimestampUnsupportedException", "reason": "TimestampUnsupported",
        "backend": backend, "command": "CreateTimestampPool",
    }
    require("unsupported" in gpu and gpu["unsupported"] == unsupported, "FEATURE_WITNESS", feature="unsupported",
            expected=unsupported, actual=gpu.get("unsupported"))


def expect_refusal(action, reason, **identifiers):
    try:
        action()
    except CellRefusal as error:
        if error.reason == reason and all(error.identifiers.get(key) == value for key, value in identifiers.items()):
            return error.record()
        raise CellRefusal("NEGATIVE_RESULT", expected=reason, actual=error.record()) from error
    raise CellRefusal("NEGATIVE_ACCEPTED", expected=reason)


def substituted_image(publish, negative, rid, digest, notices_digest):
    image = check_native_publish(publish, rid, digest, notices_digest)
    substitute = negative / image.relative_to(publish)
    substitute.parent.mkdir(parents=True)
    shutil.copyfile(image, substitute)
    shutil.copyfile(image.with_name(NOTICE_FILE), substitute.with_name(NOTICE_FILE))
    with substitute.open("ab") as stream:
        stream.write(b"same RID and filename, different bytes")
    return expect_refusal(lambda: check_native_publish(negative, rid, digest, notices_digest), "NATIVE_HASH",
                          path=str(substitute), expected=digest)


def missing_witness(report, verify):
    modified = deepcopy(report)
    del modified["packed"]["gpu"]["compute"]
    return expect_refusal(lambda: verify(modified), "FEATURE_WITNESS", feature="compute")


def wrong_stock_defaults(report, verify, rid):
    """The accepted stock receipt has to be refused for each default the engine must not give a game."""
    _, _, api, _, _ = provider_for(rid)
    changes = {
        "stockManagedProvider": (("started", "provider", "type"), f"KhaozEngine.Gpu.{api}.Internal.{api}BackendProvider"),
        "stockEnvironmentPin": (("started", "selectionSource"), "EnvironmentOverride"),
    }
    if rid == "win-x64":
        changes["stockDirect3D11"] = (("backend",), "Direct3D11Native")
    refusals = {}
    for name, (path, value) in changes.items():
        modified = deepcopy(report)
        target = modified
        for key in path[:-1]:
            target = target[key]
        target[path[-1]] = value
        refusals[name] = expect_refusal(lambda: verify(modified), "STOCK_DEFAULT")
    return refusals


def wrong_provider(report, exit_code, rid):
    pin, _, api, provider, _ = provider_for(rid)
    expected = {"reason": "WrongProvider", "pin": pin,
                "expectedProvider": f"KhaozEngine.Gpu.{api}.Internal.Cpp.{provider}",
                "actualProvider": "KhaozEngine.Smoke.GpuStartup.PackedMismatchProvider"}
    require(exit_code == 2 and report == expected, "NEGATIVE_RESULT", expected=expected, actual=report, exit=exit_code)
    return report
