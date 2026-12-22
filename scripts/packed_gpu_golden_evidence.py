"""Compare the two packed hosts with the strict source bake and required Vulkan roster."""

from pathlib import Path
import runpy
from shutil import copyfile, copyfileobj
from zipfile import ZipFile

from gpu_suite_stage import check_qualification, qualification
from native_source import source_identity
from packed_gpu_assets import LIBRARIES, NATIVE, check_hash, read_feed, read_inventory, read_json, require
from packed_gpu_golden_build import FIXTURES, write_json
from vulkan_suite_attribution import skip_approvals
from vulkan_suite_results import discoveries

EVIDENCE = runpy.run_path(str(Path(__file__).with_name("vulkan-headless-evidence.py")))
GOLDEN_RECEIPT = "packed-goldens.json"


def stage_feed(feed, manifest_digest, rid, run, branch, output):
    manifest_path = feed / "manifest.json"
    check_hash(manifest_path, manifest_digest, "FEED_MANIFEST_HASH")
    manifest, packages, _ = read_feed(feed, manifest_path, rid)
    source, producer = source_identity(), manifest["producer"]
    require(manifest["source"] == source and (producer["run"], producer["branch"]) == (run, branch),
            "FEED_CHECKOUT_IDENTITY", source=source, run=run, branch=branch)
    record = qualification(rid, read_inventory(feed)[rid], source, producer)
    output.mkdir(parents=True, exist_ok=False)
    image = output / LIBRARIES[rid]
    package = packages[NATIVE.casefold()]
    with ZipFile(feed / package["archive"]) as archive:
        member = f"runtimes/{rid}/native/{image.name}"
        require(archive.namelist().count(member) == 1, "NATIVE_PACKAGE_MEMBER", member=member)
        with archive.open(member) as origin, image.open("wb") as destination:
            copyfileobj(origin, destination)
    check_qualification(record, source, image, rid)
    write_json(output / "qualification.json", record)


def identity(directory, expected, processes=()):
    failures = [read_json(path) for path in sorted(directory.glob("identity-*.refusal.json"))]
    require(not failures, "IN_PROCESS_IDENTITY", failures=failures)
    records = {path.stem.removeprefix("identity-"): read_json(path) for path in directory.glob("identity-*.json")}
    require(records and set(processes).issubset(records), "PROCESS_IDENTITY_MISSING",
            required=sorted(processes), actual=sorted(records))
    for process, record in records.items():
        for name, entry in expected["Assemblies"].items():
            actual = record["Assemblies"].get(name)
            require(actual is not None and Path(actual["Path"]) == Path(entry["Path"])
                    and actual["Sha256"] == entry["Sha256"],
                    "MANAGED_LOAD_IDENTITY", process=process, assembly=name, actual=actual, expected=entry["Path"])
        require(set(record["Assemblies"]) == set(expected["Assemblies"]), "MANAGED_LOAD_INVENTORY", process=process)
        image = expected["Native"]
        native = record["Native"]
        require(Path(native["Path"]) == Path(image["Path"]) and native["Sha256"] == image["Sha256"]
                and native["ActualAbi"] == native["ExpectedAbi"] == image["Abi"]
                and native["RuntimeIdentifier"] == image["Rid"], "NATIVE_LOAD_IDENTITY", process=process, actual=native)
    return sorted(records)


def stage_inputs(shader_directory, source_suite, reference, stage, output):
    output.mkdir(parents=True, exist_ok=False)
    for name in FIXTURES:
        copyfile(shader_directory / name, output / name)
    copyfile(source_suite, output / "suite.json")
    copyfile(stage, output / "stage.json")
    write_json(output / "inputs.json", {
        "files": {name: EVIDENCE["sha256"](output / name) for name in (*FIXTURES, "suite.json", "stage.json")},
        "reference": EVIDENCE["sha256"](reference / "reference.json"),
    })


def verified_inputs(inputs, input_digest, reference, profile, manifest_digest, suite_digest):
    index = inputs / "inputs.json"
    check_hash(index, input_digest, "REFERENCE_INPUT_HASH")
    recorded = read_json(index)
    require(recorded["reference"] == manifest_digest and recorded["files"]["suite.json"] == suite_digest
            and set(recorded["files"]) == {*FIXTURES, "suite.json", "stage.json"}, "REFERENCE_INPUTS")
    for name, digest in recorded["files"].items():
        check_hash(inputs / name, digest, "REFERENCE_INPUT_HASH")
    frozen = EVIDENCE["verify_reference"](reference, profile, manifest_digest, suite_digest)
    bake = read_json(inputs / "suite.json")
    require(bake["tree"] == frozen["tree"] and bake["profile"] == frozen["profile"]
            and bake["validation_mode"] == "strict" and bake["provider"] == "control"
            and bake["outcomes"] == frozen["outcomes"] and EVIDENCE["device_identity"](bake) == frozen["device"],
            "REFERENCE_RECEIPT")
    return frozen, bake


def require_feed_stage(manifest, stage, digest, rid):
    producer = manifest["producer"]
    qualified = stage["producer"]
    require(stage["consumer_source"] == stage["producer_source"] == manifest["source"]
            and stage["rid"] == rid and stage["abi"] == manifest["abi"] and stage["sha256"] == digest
            and all(qualified[key] == producer[key] for key in ("repository", "workflow", "run", "attempt", "branch")),
            "FEED_STAGE_IDENTITY", feed={key: producer[key] for key in ("run", "attempt", "branch")}, stage=stage)


def required_rows(roster, cases, golden_classes):
    methods = set(map(tuple, roster["positive"]))
    methods.update(tuple(row) for group in roster["required"].values() for row in group)
    theories = {(row["assembly"], row["method"]): row["suffixes"]
                for group in roster["required_theory_rows"].values() for row in group}
    selected = {case[:2] for case in cases}
    roster_selection = {key for key in methods | theories.keys()
                        if key[1].rsplit(".", 2)[-2] in golden_classes}
    missing = roster_selection - selected
    require(not missing, "REQUIRED_GOLDEN_MISSING", methods=sorted(missing))
    for assembly, method in selected & theories.keys():
        names = {case[2] for case in cases if case[:2] == (assembly, method)}
        require({method + suffix for suffix in theories[assembly, method]} <= names,
                "REQUIRED_GOLDEN_THEORY", assembly=assembly, method=method)
    return {case for case in cases if case[:2] in methods or case[:2] in theories}


def compare(bake, control, candidate, census, roster, golden_classes):
    first = EVIDENCE["indexed_cases"](bake, census)
    second = EVIDENCE["indexed_cases"](control, census)
    third = EVIDENCE["indexed_cases"](candidate, census)
    required = required_rows(roster, census, golden_classes)
    require(required, "REQUIRED_GOLDEN_EMPTY")
    missing = [key for key in sorted(required) if any(rows[key]["outcome"] != "Passed"
               for rows in (first, second, third))]
    require(not missing, "REQUIRED_GOLDEN_FAILURE", cases=missing)
    approvals = {provider: skip_approvals(roster["skips"], {provider}) for provider in ("control", "candidate")}
    comparisons = {
        "source_vs_packed_control": EVIDENCE["match_cases"](bake, control, census, {"control": set(), "candidate": set()}),
        "source_vs_packed_candidate": EVIDENCE["match_cases"](bake, candidate, census, approvals),
        "packed_control_vs_candidate": EVIDENCE["match_cases"](control, candidate, census, approvals),
    }
    return {
        "goldens": {"verdict": "passed", "cases": len(first), "required": len(required),
                    "outcomes": {label: result["outcomes"] for label, result in (
                        ("source", bake), ("control", control), ("candidate", candidate))}},
        "differential": {label: {"matched_failures": failures, "approved_provider_skips": skips}
                         for label, (failures, skips) in comparisons.items()},
    }


def packed_verdict(results, frozen, bake, expected, golden_classes):
    receipts, censuses, processes = [], [], {}
    for provider in ("control", "candidate"):
        directory = results / provider
        receipt = read_json(directory / "suite.json")
        require(receipt["provider"] == provider and receipt["validation_mode"] == "strict"
                and receipt["tree"] == frozen["tree"] and receipt["profile"] == frozen["profile"]
                and EVIDENCE["device_identity"](receipt) == frozen["device"]
                and receipt["native_inputs"] == bake["native_inputs"]
                and receipt["native_sha256"] == (expected["Native"]["Sha256"] if provider == "candidate" else None),
                "PACKED_VULKAN_PROFILE", provider=provider)
        hosts = {row["host"].rsplit("-", 1)[1] for row in receipt["devices"]}
        processes[provider] = identity(directory, expected, hosts)
        receipts.append(receipt)
        censuses.append(discoveries(directory / "discovery.jsonl"))
    require(censuses[0] and censuses[0] == censuses[1], "PACKED_VULKAN_CENSUS")
    verdict = compare(bake, *receipts, censuses[0], EVIDENCE["read"](EVIDENCE["ROSTER"]), golden_classes)
    return {**verdict, "processes": processes, "tree": frozen["tree"], "profile": frozen["profile"],
            "device": frozen["device"], "native_sha256": expected["Native"]["Sha256"]}
