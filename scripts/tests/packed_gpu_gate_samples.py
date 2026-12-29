"""Build compact raw discovery, TRX, device and grid artifacts for desktop gate replay."""

from collections import defaultdict
from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
import re
import runpy
import shutil
import xml.etree.ElementTree as ET

import metal_suite_receipt as metal
from packed_gpu_assets import read_json, sha256
from packed_gpu_gate_cells import PROFILE, write
from packed_gpu_golden_build import FIXTURES
from packed_gpu_golden_evidence import EVIDENCE, packed_verdict, stage_inputs
from gpu_suite_stage import host_library

TESTS = Path(__file__).parent
SCRIPTS = TESTS.parent
V = runpy.run_path(str(TESTS / "vulkan-suite-evidence.test.py"))
SHARDS = runpy.run_path(str(SCRIPTS / "gpu-test-shards.py"))
REQUIRED = runpy.run_path(str(SCRIPTS.parent / "native/scripts/check-required-tests.py"))
VK = read_json(SCRIPTS / "vulkan-suite-roster.json")
TRX = V["TRX"]
RENDER = "KhaozEngine.Render.Tests"


def native_trx(path, suite, part=None):
    root = ET.Element("TestRun")
    names = REQUIRED["REQUIRED"][suite]
    if part:
        names = [name for name in names if SHARDS["native_renderer_part"](name) == part]
    ET.SubElement(root, "Counters", total=str(len(names)))
    for name in sorted(names):
        result = ET.SubElement(root, "UnitTestResult", testName=name, outcome="Passed")
        if suite in REQUIRED["TEXTURED_GOLDEN_IDENTITIES"]:
            mode, provider, device = REQUIRED["TEXTURED_GOLDEN_IDENTITIES"][suite]
            ET.SubElement(result, "StdOut").text = "KE_TEXTURED_GOLDEN_PROOF " + json.dumps(
                dict(mode=mode, provider=provider, device=device, adapter="llvmpipe", software_adapter=True,
                     validation_armed=True, validation_errors=0, disposed=True))
    path.parent.mkdir(parents=True, exist_ok=True)
    ET.ElementTree(root).write(path)


def product(folder):
    textured, sanitized = folder / "vulkan-textured-results", folder / "vulkan-sanitized-results"
    for path, suite in ((textured / "managed.trx", "managed-gpu"), (textured / "wait.trx", "managed-gpu-wait"),
                        (textured / "textured-candidate.trx", "vulkan-textured-candidate"),
                        (sanitized / "textured-sanitized.trx", "vulkan-textured-candidate"),
                        (sanitized / "paired-sanitized.trx", "vulkan-paired-renderer")):
        native_trx(path, suite)
    cases = set(REQUIRED["REQUIRED"]["ctest-gpu"])
    for domain in ("gpu", "render"):
        if domain in REQUIRED["DRIVER_CTEST_PREFIXES"]:
            cases.update(REQUIRED["ctest_groups"](domain, REQUIRED["NATIVE"])[1])
    root = ET.Element("testsuite")
    for name in cases:
        ET.SubElement(root, "testcase", name=name, status="run")
    ET.ElementTree(root).write(sanitized / "sanitized-gpu-driver.xml")


def trx_case(root, assembly, method, suffix, number, stdout, *, outcome="Passed", message=""):
    case = str(number)
    unit = ET.SubElement(root, TRX + "UnitTest", id=case, storage=assembly + ".dll")
    cls, name = method.rsplit(".", 1)
    ET.SubElement(unit, TRX + "TestMethod", className=cls, name=name, codeBase=f"/tests/{assembly}.dll")
    result = ET.SubElement(root, TRX + "UnitTestResult", testId=case, executionId=case, testName=method+suffix, outcome=outcome)
    output = ET.SubElement(result, TRX + "Output")
    ET.SubElement(output, TRX + "StdOut").text = stdout
    if message:
        ET.SubElement(ET.SubElement(output, TRX + "ErrorInfo"), TRX + "Message").text = message
    return json.dumps([assembly, method, method + suffix, case]) + "\n"


def shard(directory, target, backend, scope):
    totals = dict(SHARDS["trx_totals"](path) for path in directory.glob("*.trx"))
    write(target, dict(backend=backend, shard=scope, outcome="success", assemblies=totals))


def vulkan(folder, scope, provider, stage, *, ordinary=False, filename="suite.json", tier="strict", exceptions=False,
           leg="vulkan-native"):
    prefix = "vulkan-" if ordinary else ""
    obs = folder / (prefix + "observations")
    obs.mkdir(parents=True)
    native = stage["sha256"] if provider == "candidate" else None
    mode = "sync" if scope == "sync" else tier
    required, required_theories = V["EVIDENCE"]["required_rows"](VK, scope, leg)
    # A shard can hold no required row, and its suite still runs something.
    methods = set(map(tuple, required)) or {(RENDER, "Example.Ordinary")}
    theories = {row["method"]: row["suffixes"] for row in required_theories}
    methods.update((RENDER, name) for name in theories)
    if scope == "focused":
        methods.update(entry for group in VK["required"].values() for entry in map(tuple, group) if entry[0] == RENDER)
        methods.update(tuple(entry) for entry in VK["positive"] if entry[0] == RENDER)
        candidate_only = {tuple(entry) for group in VK["candidate_required"].values() for entry in group}
        theories.update({row["method"]: row["suffixes"] for group in VK["required_theory_rows"].values() for row in group
                         if (row["assembly"], row["method"]) not in candidate_only})
        methods.update((RENDER, name) for name in theories)
    if exceptions:
        methods.add((RENDER, "Example.Optional"))
    provider_skips = {(row["assembly"], method): row["reason"] for row in VK["skips"]
                      if row.get("provider") == provider for method in row.get("methods", [])}
    roots, records = {}, []
    adapter, version = "llvmpipe", 1
    if leg == V["EVIDENCE"]["WINDOWS"]:
        pin = V["EVIDENCE"]["PIN"]
        adapter, version = f"llvmpipe ({pin['compiler']}, 256 bits)", pin["driver_version"]
    for assembly, method in sorted(methods):
        root = roots.setdefault(assembly, ET.Element(TRX + "TestRun"))
        for suffix in theories.get(method, [""]):
            stdout = "KE_VULKAN_TEST_HOST 1"
            if assembly in VK["stock_hosts"]:
                stdout = "KE_GPU_STOCK_PROVIDER " + V["EVIDENCE"]["PROVIDERS"]["stock"][0]
            outcome, message = "Passed", ""
            if reason := provider_skips.get((assembly, method)):
                outcome, message, stdout = "NotExecuted", reason, ""
            elif method == "Example.Optional":
                outcome, message = "Failed", "same result"
                stdout += '\nKE_VULKAN_FAILURE [{"type":"Xunit.Sdk.TrueException"}]'
            records.append(trx_case(root, assembly, method, suffix, len(records), stdout, outcome=outcome, message=message))
    for assembly, root in roots.items():
        ET.ElementTree(root).write(folder / (assembly + ".trx"))
        if assembly in VK["stock_hosts"]:
            continue
        name = assembly + "-1"
        armed = mode != "off"
        trace = V["lifetime"](1, sync=mode == "sync", mode=3 if mode == "sync" else 2, layer=armed)
        trace[0]["layer_version"] = 1
        next(event for event in trace if event["kind"] == "device").update(driver_version=version, api_version=1)
        events = "".join(json.dumps(row) + "\n" for row in trace)
        (obs / "vulkan-1.jsonl").write_text(events)
        (obs / (name + ".audit.jsonl")).write_text(events)
        write(obs / (name + ".pumps.json"), [V["pump"](1, mode.title())] if armed else [])
        backend, device = V["EVIDENCE"]["PROVIDERS"][provider]
        write(obs / (name + ".device.json"), dict(Provider=backend, Device=device, Adapter=adapter, Armed=armed,
              Software=True, Errors=0, NativeSha256=native, CompletionFences=True, MsaaFour=True, SampleMask=5,
              Renderer=None if provider == "stock" or scope in ("probe", "contracts") else "managed"))
    discovery = folder / (prefix + "discovery.jsonl")
    discovery.write_text("".join(records))
    differential = not ordinary and scope not in ("probe", "contracts")
    receipt = V["EVIDENCE"]["receipt"](provider, obs, folder, discovery, native, mode, scope, VK, differential=differential,
                                       leg=leg)
    if differential:
        receipt.update(test_exit=int(exceptions))
    source = stage["consumer_source"]
    receipt.update(validation_mode=mode, tree=source["tree"], native_inputs=source["native_inputs"],
                   native_sha256=native, profile=PROFILE)
    write(folder / filename, receipt)


def metal_suite(folder, scope, provider, stage):
    obs = folder / "metal-observations"
    obs.mkdir(parents=True)
    (folder / "suite-output.log").write_text("validated")
    methods = metal.ROSTER["required"].get(scope, []) + metal.ROSTER[provider + "_required"].get(scope, [])
    grouped = defaultdict(list)
    for assembly, method in methods:
        grouped[assembly].append(method)
    records = []
    for assembly, group in grouped.items():
        host = dict(assembly=assembly, pid=12, provider=metal.PROVIDERS[provider][0])
        proof = dict(provider=host["provider"], validationSink=True, validationEvent="host", renderer="managed")
        if stage:
            proof["native"] = dict(rid=stage["rid"], abi=stage["abi"], sha256=stage["sha256"],
                                   path=str(host_library(Path("/tests"), stage["rid"])))
        write(obs / (assembly + "-12.host.json"), proof)
        write(obs / (assembly + "-12.validation-status.json"), dict(validationEvent="host", writeFailed=False))
        root, log = ET.Element(TRX + "TestRun"), []

        def record(event, purpose, payload, category="MetalValidationLogHost"):
            message = json.dumps(dict(purpose=purpose, data=payload) if purpose == "device-open"
                                 else dict(id=event, purpose=purpose, data=payload))
            log.append(json.dumps(dict(category=category, level="Info", message=message)) + "\n")

        record("host", "host", host)
        for method in group:
            for suffix in metal.ROSTER["required_theory_rows"].get(method, [""]):
                tag = str(len(records))
                devices = []
                if method not in metal.ROSTER["device_free_cases"].get(assembly, []):
                    device = dict(device=metal.PROVIDERS[provider][1], adapter="Apple GPU", deviceClass="MTLDebugDevice",
                                  appleFamily=8, validationClass="Debug", fault=None, apiValidationRequested=True,
                                  shaderValidationRequested=False, captureRequested=False)
                    record("open"+tag, "device-open", dict(device, id="open"+tag), metal.DEVICE_DIAGNOSTICS[provider])
                    devices.append(dict(device, openEvent="open"+tag, openFault=None))
                    record("case"+tag, "case", devices)
                case = dict(sink=True, validationEvent="case"+tag, devices=devices)
                stdout = "KE_METAL_TEST_HOST 12\nKE_METAL_CASE_EVIDENCE " + json.dumps(case)
                records.append(trx_case(root, assembly, method, suffix, len(records), stdout))
        ET.ElementTree(root).write(folder / (assembly + ".trx"))
        (obs / (assembly + "-12.validation.jsonl")).write_text("".join(log))
    discovery = folder / "metal-discovery.jsonl"
    discovery.write_text("".join(records))
    write(folder / "metal-suite.json", metal.receipt(provider, obs, folder, discovery, "push", scope, stage))
    if scope == "render-2":
        window_contracts(folder / "metal-window-contracts")


def window_contracts(folder):
    native_trx(folder / "metal-window-contracts.trx", "managed-metal-window-qualification")
    native_trx(folder / "metal-window-capture.trx", "managed-metal-window-capture")


def plain(folder):
    folder.mkdir(parents=True)
    root = ET.Element(TRX + "TestRun")
    trx_case(root, RENDER, "Example.Plain", "", 1, "")
    ET.ElementTree(root).write(folder / "plain.trx")


def warp(folder, scope):
    plain(folder)
    if scope in ("render-3", "render-4"):
        logs = folder.parent / ("golden-deltas-direct3d11-native-" + scope)
        logs.mkdir()
        names = sorted(p.name.split(".direct3d11-native.txt")[0] for p in (EVIDENCE["RENDER"] / "goldens").glob("*.direct3d11-native.txt"))
        (logs / "golden-deltas.direct3d11-native.txt").write_text("".join(
            name + " worst=0\n" for name in (names[:1] if scope == "render-3" else names[1:])))


def reference(folder, target, stage):
    root = folder / ("vulkan-headless-" + target + "-reference")
    evidence = root.with_name(root.name+"-evidence")
    write(evidence / "profile.json", PROFILE)
    (evidence / "loader-witness.log").write_text("witness")
    bake = evidence / "reference-control"
    vulkan(bake, "focused", "control", stage)
    (root / "grids").mkdir(parents=True)
    for path in (EVIDENCE["RENDER"] / "goldens").glob("*.vulkan-native.txt"):
        shutil.copyfile(path, root / "grids" / path.name)
    EVIDENCE["freeze"](root, bake / "suite.json")
    return root, sha256(root / "reference.json"), sha256(bake / "suite.json")


def pair(folder, scope, stage, frozen):
    name = f"vulkan-headless-{stage['rid']}-{scope}"
    directory = folder / name
    summary = folder / name.replace("headless-", "headless-summary-")
    write(directory / "profile.json", PROFILE)
    (directory / "loader-witness.log").write_text("witness")
    leg = SHARDS["HEADLESS_LEGS"][stage["rid"]]
    for provider in ("control", "candidate"):
        vulkan(directory / provider, scope, provider, stage, exceptions=scope == "render-10", leg=leg)
        if scope != "sync":
            shard(directory / provider, directory / provider / "shard.json", leg, scope)
            (summary / provider).mkdir(parents=True)
            shutil.copyfile(directory / provider / "shard.json", summary / provider / "shard.json")
        if scope == "rest":
            vulkan(directory / ("probe-" + provider), "probe", provider, stage)
    if scope == "rest":
        vulkan(directory / "contracts", "contracts", "candidate", stage)
    EVIDENCE["pair"](directory, scope, frozen)
    summary.mkdir(exist_ok=True)
    shutil.copyfile(directory / "pair.json", summary / "pair.json")


def golden(folder, stage, feed, frozen):
    root, digest, suite = frozen
    inputs = folder / "windows-packed-vulkan-inputs"
    fixtures = folder / "fixtures"
    for name in FIXTURES:
        write(fixtures / name, {})
    bake = folder / "vulkan-headless-windows-reference-evidence/reference-control/suite.json"
    stage_inputs(fixtures, bake, root, folder / "vulkan-headless-native-win-x64/qualification.json", inputs)
    results = folder / "windows-packed-vulkan-goldens"
    expected = dict(Assemblies={name: dict(Path=name, Sha256="d"*64) for name in
                    ("KhaozEngine.Native", "KhaozEngine.Gpu", "KhaozEngine.Gpu.Vulkan", "KhaozEngine.Render3D")},
                    Native=dict(Path="khaoz_native.dll", Rid="win-x64", Sha256=stage["sha256"], Abi=stage["abi"]))
    write(results / "evidence/expected.json", expected)
    shutil.copyfile(feed / "manifest.json", results / "evidence/feed.json")
    write(results / "profile.json", PROFILE)
    (results / "loader-witness.log").write_text("witness")
    for provider in ("control", "candidate"):
        vulkan(results / provider, "focused", provider, stage)
        write(results / provider / "identity-1.json", dict(Assemblies=expected["Assemblies"],
              Native=dict(Path="khaoz_native.dll", Sha256=stage["sha256"], ActualAbi=stage["abi"],
                          ExpectedAbi=stage["abi"], RuntimeIdentifier="win-x64")))
    selection = StringIO()
    with redirect_stdout(selection):
        EVIDENCE["golden_filter"]()
    classes = set(re.findall(r"FullyQualifiedName~\.([^.]+)\.", selection.getvalue()))
    verdict = packed_verdict(results, read_json(root / "reference.json"), read_json(bake), expected, classes)
    write(results / "packed-goldens.json", dict(verdict, feed_sha256=sha256(feed / "manifest.json"),
          reference_sha256=digest, bake_sha256=suite, inputs_sha256=sha256(inputs / "inputs.json")))
