"""Small package consumer and player artifacts with real digests."""

from copy import deepcopy
from pathlib import Path
import json
import runpy
import shutil

from packed_gpu_assets import sha256
from packed_gpu_receipt import STOCK_GAPS, provider_for
import packed_gpu_window
from packed_gpu_showcase_receipt import evidence_file, launches
from packed_gpu_window import PROFILES, WINDOW_HOSTS

PROFILE = {"driver": "c" * 64, "loader": "b" * 64, "validation": "d" * 64}


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value), encoding="utf-8")
    return path


def opened(host=None, provider="cpp"):
    """The host and route a window reports, on the stock host unless a test names one."""
    host = host or packed_gpu_window.STOCK_HOST
    return dict(windowHost=host, windowRoute="platform-window" if (host, provider) == ("sdl", "cpp") else "borrowed-handles")


def stock(startup):
    """Turn a pinned startup report into the one a start without a backend variable leaves."""
    startup["pin"] = None
    startup["started"]["selectionSource"] = "OsProbe"
    return startup


def stock_refusals(rid):
    _, backend, api, provider, device = provider_for(rid)
    library = f"KhaozEngine.Gpu.{api}.Internal."
    expected = dict(pin=None, backend=backend, selectionSource="OsProbe", provider=f"{library}Cpp.{provider}",
                    device=f"{library}Cpp.{device}")
    changes = dict(stockManagedProvider=dict(provider=f"{library}{api}BackendProvider"),
                   stockEnvironmentPin=dict(selectionSource="EnvironmentOverride"))
    if rid == "win-x64":
        changes["stockDirect3D11"] = dict(backend="Direct3D11Native")
    return {name: dict(reason="STOCK_DEFAULT", identifiers=dict(expected=expected, actual=expected | change))
            for name, change in changes.items()}


def loader(folder, name):
    write(folder / f"{name}-loader.json", dict(LoaderObserved=True, ManifestObserved=True, Exit=0, Profile=name))


def pin(startup, identity, rid):
    started = startup["started"]
    version = identity["package"]["version"]
    for record in started.values():
        if isinstance(record, dict) and "assembly" in record:
            record["assembly"] = record["assembly"].replace("25.0.0.0", version + ".0")
    startup["packed"]["packageVersion"] = version
    started["nativeModule"].update(actualAbi=identity["abi"], expectedAbi=identity["abi"],
                                   sha256=identity["libraries"][rid]["sha256"])
    if rid != "osx-arm64":
        started["validation"].update(requestedMode="Sync", observedMode="Sync")


def cells(test, folder, manifest, identity, rid):
    kit = runpy.run_path(str(Path(__file__).with_name("packed-gpu-window.test.py")))
    smoke = kit["WindowReceiptTests"]()
    smoke.setUp()
    test.addCleanup(smoke.doCleanups)
    headless = folder / ("gpu-packed-" + rid)
    window = folder / ("gpu-packed-window-" + rid)
    profiles = [key for key, profile in PROFILES.items() if profile.rid == rid]
    for name in profiles:
        path = window / name / "evidence"
        report, (_, session, images, *_) = smoke.fixture(name)
        pin(report, identity, rid)
        write(path / "cell.json", dict(mode="jit", rid=rid, profile=name, exit=0))
        write(path / "feed.json", manifest)
        write(path / "window.json", report)
        write(path / "window-profile.json", dict(session=session, vulkan=images, profile=name))
        (path / "window.log").touch()
        if rid == "win-x64":
            loader(window, name)
    if rid == "win-x64":
        write(headless / "TestResults/profile.json", PROFILE)
        (headless / "TestResults/loader-witness.log").write_text("verified")
    for mode in ("jit", "aot"):
        path = headless / mode / "evidence"
        report, _ = smoke.fixture(profiles[0])
        pin(report, identity, rid)
        token, _, api, provider, device = provider_for(rid)
        report["runtimeMode"] = "JIT" if mode == "jit" else "NativeAOT"
        started = report["started"]
        started.update(windowKind=None, windowingAssembly=None)
        started["device"]["type"] = f"KhaozEngine.Gpu.{api}.Internal.Cpp.{device}"
        started["adapter"].update(compute=True, timestamps=True, nativeFormatMasks=dict(colorAttachments=1),
                                  maxColorAttachments=8)
        if rid != "osx-arm64":
            started["validation"].update(requestedMode="On", observedMode="On")
        gpu = dict(metalAppleFamily=7, draw=dict(program="scaledCopy", completed=True, pixels=16, rgba8=[0,255,0,255]),
                   compute=dict(program="packed-compute", completed=True, value=17), unsupported=None)
        report["packed"].update(gpu=gpu, dynamicCodeSupported=mode == "jit", window=None)
        wrong = dict(reason="WrongProvider", pin=token, actualProvider="KhaozEngine.Smoke.GpuStartup.PackedMismatchProvider",
                     expectedProvider=f"KhaozEngine.Gpu.{api}.Internal.Cpp.{provider}")
        gap = (rid, mode) in STOCK_GAPS
        negative = dict({} if gap else stock_refusals(rid), wrongProvider=wrong,
                        substitutedImage=dict(reason="NATIVE_HASH", identifiers=dict(actual="1" * 64,
                            expected=identity["libraries"][rid]["sha256"])),
                        missingWitness=dict(reason="FEATURE_WITNESS", identifiers=dict(actual=None, feature="compute")))
        write(path / "feed.json", manifest)
        write(path / "cell.json", dict(rid=rid, mode=mode, exit=0, negative=negative) | ({} if gap else dict(stockExit=0)))
        write(path / "headless.json", report)
        if not gap:
            write(path / "stock.json", stock(deepcopy(report)))
        write(path / "wrong-provider.json", wrong)


def player(test, folder, feed, native, package, version, abi, source):
    kit = runpy.run_path(str(Path(__file__).with_name("packed-gpu-showcase.test.py")))
    fixture = kit["ShowcaseEvidenceTests"]()
    fixture.setUp()
    test.addCleanup(fixture.doCleanups)
    root = folder / "showcase-packed-win-x64"
    evidence = folder / "showcase-packed-win-x64-evidence"
    root.mkdir()
    for name in ("manifest.json", "inventory.json", package):
        shutil.copyfile(feed / name, root / name)
    shutil.copyfile(native, root / "khaoz_native.dll")
    for name in ("clrjit.dll", "coreclr.dll"):
        (root / name).write_bytes(name.encode())
    files = {p.name: sha256(p) for p in root.glob("*.dll")}
    contract = dict(version=version, abi=abi, commit=source["commit"], native="khaoz_native.dll", files=files,
                    managed={"engine.dll": "e"*64}, nativePackage=package, packageSha256=sha256(root / package),
                    manifestSha256=sha256(root / "manifest.json"))
    player_hash = sha256(write(root / "player.json", contract))
    identity = dict(source=source, manifest_sha256=contract["manifestSha256"], abi=abi,
                    libraries={"win-x64":dict(sha256=sha256(native))},
                    package=dict(version=version, sha256=contract["packageSha256"]))
    pin(fixture.startup, identity, "win-x64")
    fixture.startup["started"]["nativeModule"]["path"] = r"C:\player\khaoz_native.dll"
    report = fixture.activity(True) | opened() | dict(schema=1, environment={},
        profile="hosted-lavapipe", launch="abc", rid="win-x64",
        runtime=".NET 10.0.16", windowsBuild="10.0.26100", playerSha256=player_hash, bundle=contract,
        loaded=contract["managed"], runtimeModules={name: files[name] for name in ("coreclr.dll", "clrjit.dll")},
        startup=fixture.startup, windowsVulkan=fixture.images, playerPath=r"C:\player\KhaozEngine.Showcase.exe")
    loader(evidence, "win32-lavapipe")
    write(evidence / "handoff.json", dict(contract, playerSha256=player_hash))
    for host, renderer in launches():
        requested = None if host == packed_gpu_window.STOCK_HOST else host
        variant = report | fixture.ran(requested)
        if renderer is not None:
            variant["environment"]["KE_RENDERER"] = renderer
            variant["renderers"] = ["Managed"]
        path = write(evidence_file(evidence, "showcase", host, renderer=renderer), variant)
        write(evidence_file(evidence, "hosted", host, renderer=renderer),
              dict(images=fixture.images, launch="abc", receiptSha256=sha256(path),
                   capture=variant["captures"][0]["image"]["sha256"]))
    return identity, evidence / "showcase.json"



def presentation_probe(raw, scenario):
    profile = dict(display=":99", sessionType="x11", provider=WINDOW_HOSTS[packed_gpu_window.STOCK_HOST], denyPresent="1",
                   loaderSha256="2" * 64, icdSha256="3" * 64, driverSha256="4" * 64)
    raw["image"]["path"] = "/publish/libkhaoz_native.so"
    raw.update(loader="/test/libkhaoz_gpu_wait_fixture.so", icd="/test/lvp_icd.json", presentation=profile)
    report = raw["report"]
    if scenario == "presentation-refused":
        report.update(refusal=dict(family="VulkanBackendCreationStateException", reason="WindowPresentQueueMissing",
                      windowKind="X11", requiredExtension=None, candidateCount=1, candidateNames=["llvmpipe"],
                      candidateWindowRefusals=["WindowPresentQueueMissing"], candidateRejections=["no present queue"]))
        return

    def assembly(name):
        return dict(assembly=f"KhaozEngine.{name}, Version={raw['version']}.0, Culture=neutral")

    report.update(refusal=None, started=dict(selectionSource="EnvironmentOverride", windowKind=None,
        provider=dict(assembly("Gpu.Vulkan"), type="KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppVulkanProvider"),
        device=dict(assembly("Gpu.Vulkan"), type="KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuDevice"),
        gpuAssembly=assembly("Gpu"), nativeAssembly=assembly("Native"), qualificationAssembly=assembly("Gpu.Qualification"),
        windowingAssembly=None, nativeModule=raw["image"],
        validation=dict(apiRequested=False, apiArmed=False, errorCount=0, deviceClass=None,
                        metalShadersRequested=None, metalShadersArmed=None, requestedMode="Off", observedMode="Off"),
        adapter=dict(name="llvmpipe", software=True, nativeBackend="VulkanNative",
                     vulkan=dict(adapterKey="uuid:" + "5"*32, driver="llvmpipe", presentation=None))))


def probes(directory, rid, identity):
    sid = "1" * 32
    cases = ("warp", "d3d11-only") if rid == "win-x64" else (
        "missing-loader", "missing-driver", "missing-driver-window", "unsupported-device", "unsupported-rid",
        "presentation-headless", "presentation-refused")
    session = dict(id=sid, rid=rid, package=identity["package"], image=identity["libraries"][rid]["sha256"], processes={})
    for index, scenario in enumerate(cases, 1):
        abi = identity["abi"]
        loaded = dict(runtimeIdentifier=rid, sha256=session["image"], expectedAbi=abi, actualAbi=abi)
        cause = dict(family="VulkanBackendCreationUnsupportedException", reason="DriverMissing",
                     probe="GpuBackendSelector.IsBackendSupported", missingRequirement="A compatible Vulkan driver",
                     driverPackage=None, loaderExceptionType=None)
        report = dict(schema=1, pin="vulkan-native", backend="VulkanNative", runtimeMode="JIT", refusal=cause, started=None)
        raw = dict(scenario=scenario, version=identity["package"]["version"], rid=rid, process=index, image=loaded,
                   session=sid, manifest=identity["manifest_sha256"], loader=None, icd=None, report=report, warp=None,
                   missingLoader=False, missingDriver=False)
        if scenario.startswith("presentation-"):
            presentation_probe(raw, scenario)
            session["presentation"] = raw["presentation"]
        elif scenario == "warp":
            raw.update(warp=dict(software=True, adapter="WARP"), report=None)
        elif scenario == "unsupported-device":
            cause.update(family="VulkanBackendCreationStateException", reason="EligibleDeviceMissing",
                         candidateCount=1, candidateNames=["llvmpipe"], candidateRejections=["missing capability"])
            raw.update(loader="libkhaoz_gpu_wait_fixture.so")
        elif scenario == "unsupported-rid":
            raw.update(rid="linux-musl-x64", image=None)
            evidence = dict(runtimeIdentifier=raw["rid"], expectedAbi=abi, actualAbi=None)
            cause.update(evidence, reason="NativeLibraryUnavailable",
                         cause=dict(evidence, reason="UnsupportedRid", family="NativeLibraryUnavailableException"))
        elif scenario == "missing-loader":
            cause.update(missingRequirement="Loader unavailable")
            raw.update(missingLoader=True, loader="absent-loader", loaderRequirement="Loader unavailable")
        else:
            raw.update(missingDriver=True, icd="absent-icd.json" if scenario.startswith("missing-driver") else None)
        path = write(directory / (scenario + ".json"), raw)
        session["processes"][scenario] = dict(sha256=sha256(path), exit=0 if scenario in ("warp", "presentation-headless") else 2)
    write(directory / "session.json", session)
