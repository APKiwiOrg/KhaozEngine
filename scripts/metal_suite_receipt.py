"""Reconcile Metal test processes, per-case refusals and qualified native images."""

from collections import Counter, defaultdict
import json
from pathlib import Path
import re

from gpu_suite_stage import check_loaded, host_library
from vulkan_suite_attribution import classify
from vulkan_suite_results import discoveries, reconcile, result_rows

ROSTER = json.loads(Path(__file__).with_name("metal-suite-roster.json").read_text())
PROVIDERS = {"control": ("MetalBackendProvider", "MetalGpuDevice"), "candidate": ("CppMetalProvider", "CppMetalDevice")}
COMPLETE = {"Passed", "Failed"}


def candidate_filter(selection):
    eligible = "|".join([*(f"FullyQualifiedName~{name}" for name in ROSTER["candidate_prefixes"]),
                         *(f"FullyQualifiedName={name}" for name in ROSTER["candidate_methods"])])
    excluded = "".join(f"&FullyQualifiedName!~{name}" for name in ROSTER["control_only_cases"]["KhaozEngine.Render.Tests"])
    return f"({selection})&({eligible}){excluded}"


def candidate_failures(rows, provider):
    rules = ROSTER["parity_families"] if provider == "candidate" else []
    _, _, failures = classify(rows, rules, ROSTER["shared_shader_helpers"])
    return [{**row, "outcome": "Failed"} for row in failures]


def instrumented_hosts(provider):
    hosts = set(ROSTER["gpu_hosts"])
    if provider == "control":
        hosts.add("KhaozEngine.MapEditor.Tests")
    return hosts


def host_receipts(directory, provider, qualification, rows, problems):
    records = {}
    locations = defaultdict(set)
    for row in rows:
        for pid in row["hosts"]:
            locations[row["assembly"], pid].add(Path(row["codebase"]).parent)

    for path in sorted(directory.glob("*.host.json")):
        assembly, pid = path.name.removesuffix(".host.json").rsplit("-", 1)
        key = (assembly, pid)
        proof = json.loads(path.read_text())
        records[key] = proof
        if assembly not in instrumented_hosts(provider):
            problems.append("CONTROL_ONLY_HOST_INSTRUMENTED")
        if proof["provider"] != PROVIDERS[provider][0]:
            problems.append("PROVIDER_SUBSTITUTION")
        if proof.get("validationSink") is not True:
            problems.append("METAL_VALIDATION_SINK_UNPROVEN")
        if qualification is not None:
            bases = locations[key]
            if len(bases) != 1:
                problems.append("NATIVE_TEST_OUTPUT_UNPROVEN")
            else:
                problems.extend(check_loaded(qualification, host_library(next(iter(bases)), qualification["rid"]),
                                             proof.get("native")))
    return records


def check_case_device(device, provider, tier, problems):
    if device["device"] != PROVIDERS[provider][1]:
        problems.append("PROVIDER_SUBSTITUTION")
    if not device["adapter"] or not device["deviceClass"] or device["fault"]:
        problems.append("METAL_DEVICE_UNHEALTHY")
    if (not device["apiValidationRequested"] or device["shaderValidationRequested"] != (tier == "deep")
            or device["captureRequested"] != (tier == "capture")
            or device["validationClass"] != ("Capture" if tier == "capture" else "Validation")):
        problems.append("METAL_CASE_TIER_MISMATCH")


def required_oracles(provider, scope, rows, discovery):
    grouped = defaultdict(list)
    for row in rows:
        grouped[row["assembly"], row["method"]].append(row)
    anchors = set(map(tuple, ROSTER["positive"]))
    if provider == "candidate":
        anchors.update(map(tuple, ROSTER["candidate_positive"]))
    required = set(map(tuple, ROSTER["required"].get(scope, []))) | (anchors & grouped.keys())
    required.update(map(tuple, ROSTER[f"{provider}_required"].get(scope, [])))
    theory_rows = ROSTER["required_theory_rows"]
    selected = {(assembly, method) for assembly, method, _, _ in discovery}
    candidate_only = set(map(tuple, ROSTER["candidate_positive"])) if provider == "control" else set()
    required.update((assembly, method) for assembly, method in selected - candidate_only if method in theory_rows)
    missing = []
    for key in sorted(required):
        group = grouped[key]
        names = Counter(row["test"] for row in group)
        expected = Counter(key[1] + suffix for suffix in theory_rows.get(key[1], [""]))
        if names != expected or any(row["outcome"] not in COMPLETE or
                                     (key in anchors and row["outcome"] != "Passed") for row in group):
            missing.append(key)
    return required, missing


def case_evidence(executed, hosts, provider, tier, required, problems):
    device_free, unproven, proofs = [], [], {}
    for row in executed:
        identity = (row["assembly"], row["method"])
        if row["assembly"] not in instrumented_hosts(provider):
            continue
        if len(row["hosts"]) != 1 or (row["assembly"], row["hosts"][0]) not in hosts:
            unproven.append(row["test"])
            continue
        payloads = row.get("case_evidence", [])
        if row["method"] in ROSTER["device_free_cases"].get(row["assembly"], []):
            if any(payload.get("devices") for payload in payloads):
                problems.append("DEVICE_FREE_CASE_USED_A_DEVICE")
            device_free.append({key: row[key] for key in ("assembly", "method", "test", "case_id")})
            continue
        proof = payloads[0] if len(payloads) == 1 else {}
        devices = proof.get("devices", [])
        if devices or provider == "candidate" or identity in required:
            if proof.get("sink") is not True:
                problems.append("METAL_VALIDATION_SINK_UNPROVEN")
            if not devices:
                problems.append("METAL_CASE_DEVICE_UNPROVEN")
            for device in devices:
                check_case_device(device, provider, tier, problems)
            proofs[row["assembly"], row["case_id"]] = devices
    if unproven:
        problems.append("METAL_RESULT_HOST_UNPROVEN")
    return proofs, device_free, unproven


def attach_unsupported_proofs(failures, devices):
    capability = {rule["reason"]: rule["capability"] for rule in ROSTER["unsupported"]}
    for row in failures:
        boundary = row["first_refusal"]
        feature = capability.get(boundary.get("reason")) if boundary else None
        observed = devices.get((row["assembly"], row["case_id"]), [])
        if feature and observed and all(device.get(feature) is False for device in observed):
            row["unsupported_proof"] = [{"capability": feature, "observed": False, "adapter": device["adapter"],
                                         "device_class": device["deviceClass"]} for device in observed]


def receipt(provider, directory, results, discovery, tier, scope, qualification):
    expected = discoveries(discovery)
    rows = list(result_rows(sorted(results.glob("*.trx")), prefix="KE_METAL"))
    census = reconcile(expected, rows)
    totals = Counter(row["outcome"] for row in rows)
    executed = [row for row in rows if row["outcome"] in COMPLETE]
    problems = []
    if not expected or not executed:
        problems.append("EMPTY_SELECTION")
    if any(census.values()):
        problems.append("TEST_CENSUS_MISMATCH")

    hosts = host_receipts(directory, provider, qualification, rows, problems)
    expected_hosts = {assembly for assembly, _, _, _ in expected} & instrumented_hosts(provider)
    if expected_hosts - {assembly for assembly, _ in hosts}:
        problems.append("METAL_HOST_PROOF_MISSING")

    required, missing = required_oracles(provider, scope, rows, expected)
    if missing:
        problems.append("REQUIRED_METAL_ORACLE_MISSING")
    dormant = [row["test"] for row in rows if (row["assembly"], row["method"]) in required
               and row["outcome"] == "Passed" and re.search(r"(?im)^\s*dormant:", row["reason"])]
    if dormant:
        problems.append("REQUIRED_METAL_ORACLE_DORMANT")

    devices, device_free, unproven = case_evidence(executed, hosts, provider, tier, required, problems)
    failures = candidate_failures(rows, provider)
    if provider == "candidate":
        attach_unsupported_proofs(failures, devices)
        if totals["NotExecuted"]:
            problems.append("UNPROVEN_CANDIDATE_SKIP")
    if totals["Failed"]:
        problems.append("METAL_CASE_FAILED")
    if any(outcome not in COMPLETE | {"NotExecuted"} for outcome in totals):
        problems.append("METAL_CASE_INCOMPLETE")

    log = results / "suite-output.log"
    log_lines = log.read_text(errors="replace").splitlines() if log.is_file() else []
    loss = [line for line in log_lines if re.search(r"\[(?:ERROR|FATAL)\].*\[MetalDeviceLossLatch\]", line)]
    if loss:
        problems.append("METAL_DEVICE_LOSS")
    if not log.is_file():
        problems.append("METAL_VALIDATION_LOG_MISSING")

    control_only = [row for row in rows if any(
        f".{name}." in f".{row['method']}." for name in ROSTER["control_only_cases"].get(row["assembly"], []))]
    if provider == "candidate" and control_only:
        problems.append("CONTROL_ONLY_CASE_ON_CANDIDATE")

    return {"provider": provider, "tier": tier, "scope": scope, "native": qualification, "expected": sum(expected.values()),
            "executed": len(executed), "outcomes": dict(totals), "census": census, "required": sorted(required),
            "missing": missing, "dormant": dormant, "unproven": unproven, "device_loss": loss,
            "hosts": [{"assembly": assembly, "pid": pid, **proof} for (assembly, pid), proof in hosts.items()],
            "devices": [{"assembly": assembly, "case_id": case_id, "observations": observed}
                        for (assembly, case_id), observed in devices.items()],
            "device_free_cases": device_free, "case_failures": failures,
            "control_only_hosts": sorted(set(ROSTER["control_only_hosts"]) & {row["assembly"] for row in rows}),
            "control_only_cases": ROSTER["control_only_cases"],
            "control_only_executed": [{"assembly": row["assembly"], "test": row["test"], "outcome": row["outcome"]}
                                      for row in control_only],
            "skipped": [{"assembly": row["assembly"], "test": row["test"], "reason": row["reason"]}
                        for row in rows if row["outcome"] == "NotExecuted"],
            "problems": sorted(set(problems))}
