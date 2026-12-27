"""Replay the frozen, roster-backed suite receipts and their raw discovery and TRX rows."""

from collections import Counter
from decimal import Decimal
from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
import re
import runpy
from xml.etree import ElementTree as ET

import metal_suite_receipt
from packed_gpu_assets import read_json, require, sha256
from packed_gpu_gate_routes import METAL, PACKED, PROVIDERS, SCRIPTS, SHARDS, STOCK_METAL, VULKAN
from packed_gpu_golden_evidence import GOLDEN_RECEIPT, EVIDENCE, packed_verdict, verified_inputs

VK = runpy.run_path(str(SCRIPTS / "vulkan-suite-evidence.py"))
REQUIRED = runpy.run_path(str(SCRIPTS.parent / "native/scripts/check-required-tests.py"))


def one(directory, suffix):
    matches = [path for path in directory.rglob(Path(suffix).name)
               if path.is_file() and path.relative_to(directory).as_posix().endswith(suffix)]
    require(len(matches) == 1, "REQUIRED_FILE", file=suffix)
    return matches[0]


def replay(saved, actual):
    require(not actual["problems"], "SUITE", problems=actual["problems"])
    normalized = json.loads(json.dumps(actual))
    require(all(saved[key] == value for key, value in normalized.items()), "SUITE_REPLAY")


def vulkan(directory, provider, tier, scope, source, library, *, ordinary=False, differential=False,
           filename="suite.json", windows=False, leg=SHARDS["LINUX_VULKAN"]):
    prefix = "vulkan-" if ordinary else ""
    report = read_json(directory / filename)
    native = library if provider == "candidate" else None
    require(report["native_sha256"] == native and report["validation_mode"] == tier
            and report["tree"] == source["tree"] and report["native_inputs"] == source["native_inputs"],
            "VULKAN_IDENTITY")
    actual = VK["receipt"](provider, directory / (prefix + "observations"), directory,
                           directory / (prefix + "discovery.jsonl"), native, tier, scope, VULKAN,
                           differential=differential, windows=windows, leg=leg)
    replay(report, actual)
    failed = report["outcomes"].get("Failed", 0)
    require(report["test_exit"] == int(bool(failed)) if differential else not failed, "TEST_EXIT")
    device, *driver = EVIDENCE["device_identity"](report)
    required, theories = VK["required_rows"](VULKAN, scope, leg)
    return dict(device=device, driver=driver, counts=report["outcomes"], skipped=report["skipped"],
                known=report["known_control_findings"], injected=report["expected_validation_errors"],
                required=required, theories=theories)


def window_contracts(directory):
    for receipt, suite in (("contracts", "qualification"), ("capture", "capture")):
        trx = ET.parse(directory / f"metal-window-contracts/metal-window-{receipt}.trx")
        REQUIRED["check_results"](trx.getroot(), "managed-metal-window-" + suite)
        methods = {item.attrib["testName"].split("(")[0] for item in trx.findall(".//{*}UnitTestResult")}
        require(methods.issuperset(METAL["window_" + suite]), "COCOA_CONTRACTS")
    return sorted({*METAL["window_qualification"], *METAL["window_capture"]})


def metal(directory, row, scope, stage):
    report = read_json(directory / "metal-suite.json")
    actual = metal_suite_receipt.receipt(row.provider, directory / "metal-observations", directory,
                                        directory / "metal-discovery.jsonl", row.tier, scope, stage)
    replay(report, actual)
    devices = {(d["adapter"], d["deviceClass"], d["appleFamily"]) for case in actual["devices"]
               for d in case["observations"]}
    result = dict(device=sorted(devices), driver=None, counts=actual["outcomes"], required=actual["required"],
                  skipped=actual["skipped"], known=actual["known_control_failures"],
                  gap="Metal reports the device class and Apple family without a standalone driver build.")
    if scope == "render-2":
        result["candidate_window_contracts"] = window_contracts(directory)
    return result


def product_gpu(directory, name):
    if name == "startup-refusals":
        suites = {"managed.trx": "managed-gpu", "wait.trx": "managed-gpu-wait"}
    elif name == "vulkan":
        suites = {f"textured-{provider}.trx": "vulkan-textured-" + provider for provider in PROVIDERS}
    else:
        suites = {"textured-sanitized.trx": "vulkan-textured-candidate", "paired-sanitized.trx": "vulkan-paired-renderer",
                  "sanitized-gpu-driver.xml": "ctest-gpu"}
    domains = read_json(SCRIPTS.parent / "native/ci/build-recipe.json")["linux_verification"]["scene_domains"]
    cases, devices = {}, set()
    for filename, suite in suites.items():
        root = ET.parse(directory / filename).getroot()
        cases[filename] = REQUIRED["check_results"](root, suite, domains)
        for output in root.findall(".//{*}StdOut"):
            for line in (output.text or "").splitlines():
                if line.strip().startswith("KE_TEXTURED_GOLDEN_PROOF "):
                    devices.add(json.loads(line.strip().split(" ", 1)[1])["adapter"])
    result = dict(required_results=cases)
    if devices:
        result.update(device=sorted(devices), gap="The textured proof identifies the adapter without a driver build.")
    if name == "vulkan":
        result["requested_modes"] = {"driver": "On", "textured-control": "Sync", "textured-candidate": "Sync"}
    elif name == "sanitized":
        result["requested_modes"] = {"textured-sanitized": "Sync", "paired-sanitized": "Strict"}
    if name == "startup-refusals":
        result["refusals"] = sorted(method for method in REQUIRED["REQUIRED"]["managed-gpu"]
                                    if "PinnedStartupReportsLibraryAndDriverRefusals" in method)
        require(result["refusals"], "STARTUP_REFUSALS")
    return result


def shard_counts(row, archives, leg, scope):
    shard = read_json(archives.get(row.route, row.artifacts[0]) / f"{leg}-{scope}.json")
    require((shard["backend"], shard["shard"], shard["outcome"]) == (leg, scope, "success"), "SHARD_REPORT")
    totals = {}
    for path in sorted(archives.get(row.route, row.artifacts[-1]).glob("*.trx")):
        record = SHARDS["trx_totals"](path)
        if record:
            assembly, stats = record
            totals.setdefault(assembly, Counter()).update(stats)
    require(totals and totals == shard["assemblies"], "SHARD_CENSUS")
    return sum(totals.values(), Counter())


def stock_metal(row, archives):
    if row.name not in SHARDS["shards"](STOCK_METAL):
        return {}
    counts = shard_counts(row, archives, STOCK_METAL, row.name)
    require(counts["passed"] > 0 and not counts["failed"], "STOCK_METAL_RESULTS")
    result = dict(counts=dict(counts), device=None, driver=None,
                  gap="The stock Metal job records test results without a per-shard device witness.")
    if row.name == "render-2":
        result["candidate_window_contracts"] = window_contracts(archives.get(row.route, row.artifacts[-1]))
    return result


def matrix(row, archives, identity, metal_stage):
    api, provider, scope = row.name.split("/")
    if scope == "summary":
        return {}
    directory = archives.get(row.route, row.artifacts[-1])
    if provider == "native-renderer":
        receipt = f"native-renderer-{api.removeprefix('windows-')}-native.trx"
        cases = REQUIRED["check_results"](ET.parse(directory / receipt).getroot(), f"{api}-native-renderer",
                                          native_part=None if scope == "suite" else scope)
        return dict(required_results={receipt: cases})
    if scope != "sync":
        counts = shard_counts(row, archives, api + "-native", scope)
    if api == "metal":
        return metal(directory, row, scope, metal_stage if provider == "candidate" else None)
    if api == "direct3d11":
        require(counts["passed"] > 0 and not counts["failed"], "WARP_RESULTS")
        return dict(counts=dict(counts), device=None, driver=None,
                    gap="The WARP job records test results without a per-shard adapter or driver witness.")
    source = identity["source"]
    digest = identity["libraries"][row.platform]["sha256"]
    if api == "windows-vulkan":
        return vulkan(directory, provider, row.tier, scope, source, digest, ordinary=True, filename="vulkan-suite.json",
                      windows=True, leg=SHARDS["WINDOWS_VULKAN"])
    result = vulkan(directory, provider, row.tier, scope, source, digest, ordinary=True, filename="vulkan-suite.json")
    result["probe"] = vulkan(directory / "vulkan-probe", provider, row.tier, "probe", source, digest,
                             filename="probe.json")["counts"]
    if scope == "rest" and provider == "candidate":
        result["contracts"] = vulkan(directory / "vulkan-native-contracts", provider, row.tier, "contracts",
                                     source, digest, filename="receipt.json")["counts"]
    return result


def grid(path):
    lines = path.read_text(encoding="utf-8-sig").splitlines()
    values = [Decimal(part) for line in lines if not line.startswith("#") for part in line.split()]
    require(len(values) == 32 * 18 * 3 and all(value.is_finite() and 0 <= value <= 1 for value in values), "GRID")
    return values


def portability(reference, logs, committed):
    deltas = {}
    for path in logs:
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            match = re.fullmatch(r"(.+) worst=(\d+(?:\.\d{1,4})?)", line)
            require(match is not None, "WARP_DELTA")
            name, value = match.groups()
            deltas[name] = max(deltas.get(name, Decimal(0)), Decimal(value))
    scenes = {path.name.removesuffix(".vulkan-native.txt") for path in reference.glob("*.vulkan-native.txt")}
    require(scenes and scenes == deltas.keys(), "WARP_CENSUS")
    bounds = {}
    for name in sorted(scenes):
        vk = grid(reference / f"{name}.vulkan-native.txt")
        warp = grid(committed / f"{name}.direct3d11-native.txt")
        # GoldenDeltaLog and the frozen Vulkan grid each round to four decimal places.
        bound = max(abs(a - b) for a, b in zip(vk, warp)) + deltas[name] + Decimal("0.0001")
        require(deltas[name] <= Decimal("0.01") and bound <= Decimal("0.20"), "WARP_PORTABILITY")
        bounds[name] = str(bound)
    return bounds


def reference(row, archives, identity):
    root, evidence = (archives.get(row.route, name) for name in row.artifacts[:2])
    bake = evidence / "reference-control"
    frozen = (root, sha256(root / "reference.json"), sha256(bake / "suite.json"))
    record = EVIDENCE["verify_reference"](root, evidence / "profile.json", *frozen[1:])
    result = vulkan(bake, "control", "strict", "focused", identity["source"], None,
                    differential=True, windows=row.platform == "win-x64")
    require(record["device"] == [result["device"], *result["driver"]] and record["outcomes"] == result["counts"]
            and record["profile"] == read_json(bake / "suite.json")["profile"], "REFERENCE_BAKE")
    if row.platform == "win-x64":
        require((evidence / "loader-witness.log").stat().st_size > 0, "LOADER_WITNESS")
    if row.route == "vulkan-headless-windows":
        logs = [archives.get("all", f"golden-deltas-direct3d11-native-render-{shard}") /
                "golden-deltas.direct3d11-native.txt" for shard in (3, 4)]
        result["warp_channel_upper_bounds"] = portability(root / "grids", logs, EVIDENCE["RENDER"] / "goldens")
    return frozen, dict(**result, reference_sha256=frozen[1], bake_sha256=frozen[2], profile=record["profile"],
                        grids=len(record["grids"]))


def headless(row, archives, identity, frozen):
    directory, summary = (archives.get(row.route, name) for name in row.artifacts)
    pair = read_json(directory / "pair.json")
    require(read_json(summary / "pair.json") == pair, "PAIR_SUMMARY")
    source, library = identity["source"], identity["libraries"][row.platform]["sha256"]
    windows = row.platform == "win-x64"
    if windows:
        require((directory / "loader-witness.log").stat().st_size > 0, "LOADER_WITNESS")
    results = {}
    for provider in PROVIDERS:
        results[provider] = vulkan(directory / provider, provider, row.tier, row.name, source, library,
                                   differential=True, windows=windows, leg=SHARDS["HEADLESS_LEGS"][row.platform])
        if row.name != "sync":
            shard = read_json(directory / provider / "shard.json")
            require(shard["outcome"] == "success" and shard["shard"] == row.name
                    and read_json(summary / provider / "shard.json") == shard, "SHARD_SUMMARY")
        if row.name == "rest":
            results[provider]["probe"] = vulkan(directory / ("probe-" + provider), provider, row.tier,
                                                 "probe", source, library, windows=windows)["counts"]
    if row.name == "rest":
        results["candidate"]["contracts"] = vulkan(directory / "contracts", "candidate", row.tier, "contracts",
                                                    source, library, windows=windows)["counts"]
    EVIDENCE["pair"](directory, row.name, frozen)
    require(read_json(directory / "pair.json") == pair, "PAIR_REPLAY")
    return dict(device=pair["device"][0], driver=pair["device"][1:], profile=pair["profile"],
                providers=results, cases=pair["cases"], reference_sha256=pair["reference_sha256"],
                matched_failures=pair["matched_failures"], approved_provider_skips=pair["approved_provider_skips"])


def goldens(row, archives, identity, frozen):
    folder = archives.get(PACKED, row.artifacts[0])
    receipt = one(folder, GOLDEN_RECEIPT)
    saved = read_json(receipt)
    require((receipt.parent / "loader-witness.log").stat().st_size > 0, "LOADER_WITNESS")
    inputs = archives.get(PACKED, "windows-packed-vulkan-inputs")
    expected = read_json(one(folder, "evidence/expected.json"))
    native = identity["libraries"]["win-x64"]
    require({"KhaozEngine.Native", "KhaozEngine.Gpu", "KhaozEngine.Gpu.Vulkan", "KhaozEngine.Render3D"}
            <= expected["Assemblies"].keys(), "GOLDEN_ASSEMBLIES")
    require(read_json(one(folder, "evidence/feed.json")) == read_json(archives.get(PACKED, "qualified-desktop-feed") / "manifest.json"),
            "GOLDEN_FEED")
    require(saved["feed_sha256"] == identity["manifest_sha256"] and saved["reference_sha256"] == frozen[1]
            and saved["bake_sha256"] == frozen[2] and expected["Native"]["Sha256"] == native["sha256"]
            and expected["Native"]["Abi"] == native["abi"] and expected["Native"]["Rid"] == "win-x64",
            "GOLDEN_IDENTITY")
    reference_row, bake = verified_inputs(inputs, saved["inputs_sha256"], frozen[0], receipt.parent / "profile.json",
                                          *frozen[1:])
    for provider in PROVIDERS:
        vulkan(receipt.parent / provider, provider, "strict", "focused", identity["source"], native["sha256"],
               differential=True, windows=True)
    selection = StringIO()
    with redirect_stdout(selection):
        EVIDENCE["golden_filter"]()
    classes = set(re.findall(r"FullyQualifiedName~\.([^.]+)\.", selection.getvalue()))
    actual = packed_verdict(receipt.parent, reference_row, bake, expected, classes)
    require(all(saved[k] == v for k, v in actual.items()) and actual["goldens"]["verdict"] == "passed", "GOLDEN_VERDICT")
    return dict(device=saved["device"][0], driver=saved["device"][1:], counts=saved["goldens"],
                exceptions=saved["differential"], receipt_sha256=sha256(receipt), reference_sha256=frozen[1])
