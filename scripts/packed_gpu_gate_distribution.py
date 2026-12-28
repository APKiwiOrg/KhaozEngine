"""Reconcile the authorized feed, publishes, window pairs and player with Product CI."""

from pathlib import Path, PureWindowsPath
import subprocess
import sys
from xml.etree import ElementTree as ET

from packed_gpu_assets import LIBRARIES, NOTICE_FILE, read_json, require, sha256
from packed_gpu_gate_host import REPO
from packed_gpu_gate_physical import window_pair
from packed_gpu_gate_routes import MINIMUM, PACKED
from packed_gpu_gate_suites import one
from packed_gpu_receipt import STOCK_GAPS, check_success, missing_witness, wrong_provider, wrong_stock_defaults
from packed_gpu_showcase_receipt import check_bundle, check_presentation, evidence_file, launches
from packed_gpu_sizes import collect as collect_sizes
import packed_gpu_window
from packed_gpu_window import PROFILES, check_window_receipt
from gpu_suite_stage import check_qualification
from native_stage import abi_version, domain_set


def product_identity(identity, evidence, branch):
    producer = identity["producer"]
    require(producer["repository"] == REPO and producer["workflow"] == "product-ci.yml"
            and producer["branch"] == branch and set(producer["rid_artifacts"]) == set(LIBRARIES), "PRODUCER")
    records = dict(producer["rid_artifacts"], package=producer["package_archive"])
    for key, item in records.items():
        job = evidence["product/" + key]
        artifact, = job["artifacts"].values()
        require((producer["run"], producer["attempt"], item["job"]) == (job["run"], job["attempt"], job["job"])
                and all(item[k] == artifact[k] for k in ("id", "sha256")), "PRODUCER_ARTIFACT", row="product/" + key)


def feed_proof(archives, source):
    feed = archives.get(PACKED, "qualified-desktop-feed")
    sizes = archives.get(PACKED, "desktop-sizes")
    manifest = read_json(feed / "manifest.json")
    digest = sha256(feed / "manifest.json")
    version = ET.parse("Directory.Build.props").findtext("./PropertyGroup/KhaozEngineVersion")
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", "native/scripts/check-native-abi.py", "--list-domains"], text=True).strip())
    require(manifest["source"] == source and manifest["version"] == version and manifest["abi"] == abi_version()
            and manifest["domains"] == domains, "FEED_IDENTITY")
    for filename in ("manifest.json", "inventory.json"):
        require(sha256(feed / filename) == sha256(sizes / filename), "SIZE_FEED")
    rows = archives.directory / "publishes"
    rows.mkdir()
    for rid in LIBRARIES:
        pair = archives.get(PACKED, f"desktop-publish-sizes-{rid}") / f"{rid}.json"
        (rows / pair.name).write_bytes(pair.read_bytes())
    actual = collect_sizes(feed, digest, rows)
    saved = read_json(sizes / "desktop-sizes.json")
    for key in ("python", "zlib"):
        actual["tools"][key] = saved["tools"][key]
    require(actual == saved, "SIZE_REPLAY")
    package = {key: actual["package"][key] for key in ("id", "version", "sha256")}
    libraries = {rid: dict(sha256=item["library"]["sha256"], rid=rid, abi=manifest["abi"])
                 for rid, item in actual["stage"].items()}
    identity = dict(source=source, manifest_sha256=digest, producer=manifest["producer"], package=package,
                    libraries=libraries, domains=domains, abi=manifest["abi"], inventory_sha256=manifest["inventory_sha256"])
    return identity, manifest, actual


def bind_stage(stage, identity, rid):
    producer = identity["producer"]
    actual = stage["producer"]
    require(stage["consumer_source"] == stage["producer_source"] == identity["source"]
            and all(stage[k] == v for k, v in identity["libraries"][rid].items())
            and all(actual[k] == producer[k] for k in ("repository", "workflow", "run", "attempt"))
            and actual.get("branch", producer["branch"]) == producer["branch"], "STAGE_IDENTITY")
    if actual != producer:
        artifact = actual["rid_artifacts"]["khaoz-native-stage-" + rid]
        require(all(artifact[k] == producer["rid_artifacts"][rid][k] for k in ("id", "sha256")), "STAGE_ARCHIVE")


def stage_proof(directory, identity, rid):
    stage = read_json(directory / "qualification.json")
    bind_stage(stage, identity, rid)
    check_qualification(stage, identity["source"], directory / LIBRARIES[rid], rid)
    return stage


def minimum(archives, identity, sizes):
    directory = archives.get(MINIMUM, MINIMUM)
    stage = read_json(directory / "qualification.json")
    bind_stage(stage, identity, "osx-arm64")
    producer = stage["producer"]
    package = sizes["package"]
    require(all(producer["package_archive"][key] == identity["producer"]["package_archive"][key]
                for key in ("id", "sha256")) and producer["package"] == dict(name=package["archive"], sha256=package["sha256"])
            and read_json(directory / "packages.json")[package["archive"]] == package["sha256"]
            and sha256(directory / NOTICE_FILE) == sizes["entries"][NOTICE_FILE]["sha256"], "METAL_PACKAGE")
    report = read_json(directory / "draw.json")
    device = report["device"]
    require(report["rid"] == "osx-arm64" and report["os"].split()[-1].startswith("15.")
            and report["image"]["Sha256"] == stage["sha256"] and report["image"]["Abi"] == stage["abi"]
            and device["Device"] == "CppMetalDevice" and device["DeviceClass"] == "MTLDebugDevice"
            and device["ApiValidationRequested"] is True and device["Fault"] is None
            and report["readback"] == dict(pixels=16, rgba8=[0, 255, 0, 255]) and report["disposed"] is True,
            "METAL_MINIMUM")
    return dict(device=device["Adapter"], driver=report["os"], apple_family=device["AppleFamily"])


def vulkan_pair(row, directory, identity):
    prefix = f"profile-{row.name}-"
    expected, managed, cpp = (read_json(directory / (prefix + role + ".json")) for role in ("expected", "managed", "cpp"))
    require(expected["stage"] and read_json(directory / "profile-stage.json") == expected["stage"], "DIAGNOSTIC")
    bind_stage(expected["stage"], identity, row.platform)
    return window_pair(row.name, expected, managed, cpp)


def loader(directory, profile):
    result = read_json(one(directory, f"{profile}-loader.json"))
    require(result["LoaderObserved"] is True and result["ManifestObserved"] is True
            and result["Exit"] == 0 and result["Profile"] == profile, "LOADER_WITNESS")


def adapter(started, os):
    device = started["adapter"]
    vulkan = device.get("vulkan")
    return dict(device=device["name"], driver=vulkan["driver"] if vulkan else os,
                presentation=vulkan.get("presentation") if vulkan else None)


def headless_receipts(row, root, cell, args):
    """Check the pinned and the stock receipt of one headless cell and replay its negatives. A named gap carries no stock evidence."""
    rid, mode = row.platform, row.name.split("/")[-1]
    negatives, stocked = cell["negative"], (root / "stock.json").is_file()
    if (rid, mode) in STOCK_GAPS:
        require(not stocked and "stockExit" not in cell and not [name for name in negatives if name.startswith("stock")],
                "STOCK_GAP", row=row.key)
    else:
        require(stocked and type(cell.get("stockExit")) is int, "STOCK_RECEIPT", row=row.key)
    pinned = read_json(root / "headless.json")

    def verify(record):
        check_success(record, cell["exit"], rid, mode, *args, True)

    def verify_stock(record):
        check_success(record, cell["stockExit"], rid, mode, *args, True, stock=True)

    verify(pinned)
    reports, stock_negatives = (pinned,), {}
    if stocked:
        stock = read_json(root / "stock.json")
        verify_stock(stock)
        reports, stock_negatives = (pinned, stock), wrong_stock_defaults(stock, verify_stock, rid)
    replaced = negatives["substitutedImage"]
    require(negatives["missingWitness"] == missing_witness(pinned, verify)
            and negatives["wrongProvider"] == wrong_provider(read_json(root / "wrong-provider.json"), 2, rid)
            and stock_negatives.items() <= negatives.items()
            and replaced["reason"] == "NATIVE_HASH" and replaced["identifiers"]["expected"] == args[-1]
            and replaced["identifiers"]["actual"] != args[-1], "PACKED_REFUSAL")
    return reports


def cell(row, directory, manifest, identity):
    rid = row.platform
    window = row.name.startswith("window/")
    name = row.name.split("/")[-1]
    root = one(directory, name + "/evidence/cell.json").parent
    cell = read_json(root / "cell.json")
    report = read_json(root / ("window.json" if window else "headless.json"))
    require(read_json(root / "feed.json") == manifest and cell["rid"] == rid
            and cell["mode"] == ("jit" if window else name) and type(cell["exit"]) is int, "PACKED_CELL")
    started = report["started"]
    native = Path(started["nativeModule"]["path"])
    require(PureWindowsPath(str(native)).name == LIBRARIES[rid], "NATIVE_PATH")
    args = (manifest["version"], manifest["abi"], native, identity["libraries"][rid]["sha256"])
    if window:
        profile = read_json(root / "window-profile.json")
        require(profile["profile"] == cell["profile"] == name, "WINDOW_PROFILE")
        check_window_receipt(report, cell["exit"], PROFILES[name], profile["session"], profile["vulkan"],
                             *args, root / "window.log", packed_gpu_window.STOCK_HOST)
        if rid == "win-x64":
            loader(directory, name)
        reports = (report,)
    else:
        reports = headless_receipts(row, root, cell, args)
    result = adapter(started, report["packed"]["os"])
    if rid != "osx-arm64":
        validation = started["validation"]
        if not window:
            require(all(record["started"]["validation"].get(key) == "On" for record in reports
                        for key in ("requestedMode", "observedMode")), "VALIDATION_MODE")
        result.update(requested_mode=validation["requestedMode"], observed_mode=validation["observedMode"])
    if rid == "win-x64" and not window:
        profile = read_json(one(directory, "TestResults/profile.json"))
        require(set(profile) == {"driver", "loader", "validation"}
                and all(record["packed"]["windowsVulkan"][role]["sha256"] == value for record in reports
                        for role, value in profile.items())
                and one(directory, "TestResults/loader-witness.log").stat().st_size > 0, "LOADER_WITNESS")
        result["profile"] = profile
    if not window:
        result["refusals"] = {key: item["reason"] for key, item in cell["negative"].items()}
        if (rid, name) in STOCK_GAPS:
            result["gap"] = STOCK_GAPS[rid, name]
        else:
            result["stock"] = {key: reports[1]["started"][key]["type"].rsplit(".", 1)[1] for key in ("provider", "device")}
    return result


def showcase(archives, identity):
    player = archives.get(PACKED, "showcase-packed-win-x64")
    evidence = archives.get(PACKED, "showcase-packed-win-x64-evidence")
    loader(evidence, "win32-lavapipe")
    path = one(evidence, "showcase.json")
    handoff = read_json(path.parent / "handoff.json")
    digest = handoff.pop("playerSha256")
    require(handoff == read_json(player / "player.json") and handoff["commit"] == identity["source"]["commit"]
            and handoff["manifestSha256"] == identity["manifest_sha256"]
            and handoff["packageSha256"] == identity["package"]["sha256"]
            and handoff["files"][handoff["native"]] == identity["libraries"]["win-x64"]["sha256"], "PLAYER_PACKAGE")
    receipts = {}
    for host, renderer in launches():
        receipt, witness = (evidence_file(path.parent, stem, host, renderer=renderer) for stem in ("showcase", "hosted"))
        hosted = read_json(one(path.parent, witness.name))
        receipt = one(path.parent, receipt.name)
        requested = None if host == packed_gpu_window.STOCK_HOST else host
        report = check_bundle(receipt, player, digest, requested=requested, hosted=True, images=hosted["images"],
                              launch=hosted["launch"], renderer=renderer)
        check_presentation(report, True)
        require(sha256(receipt) == hosted.get("receiptSha256"), "SHOWCASE_RECEIPT_HASH")
        require(report["captures"][0]["image"]["sha256"] == hosted["capture"], "SHOWCASE_CAPTURE")
        receipts[host, renderer] = report, hosted

    report, hosted = receipts[packed_gpu_window.STOCK_HOST, None]
    started = report["startup"]["started"]
    validation = started["validation"]
    return dict(**adapter(started, report["windowsBuild"]), player_sha256=digest,
                requested_mode=validation["requestedMode"], observed_mode=validation["observedMode"],
                receipt_sha256=hosted["receiptSha256"], capture_sha256=hosted["capture"],
                gap="Hosted capture only. Physical Windows acceptance is separate.")
