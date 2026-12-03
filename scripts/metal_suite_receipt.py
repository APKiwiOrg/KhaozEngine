"""Reconcile Metal test processes, per-case refusals and qualified native images."""

from collections import Counter
import json
from pathlib import Path
import re

from gpu_suite_stage import check_loaded, host_library
from vulkan_suite_attribution import classify
from vulkan_suite_results import discoveries, reconcile, result_rows

ROSTER = json.loads(Path(__file__).with_name("metal-suite-roster.json").read_text())
PROVIDERS = {"control": ("MetalBackendProvider", "MetalGpuDevice"), "candidate": ("CppMetalProvider", "CppMetalDevice")}


def candidate_filter(selection):
    eligible = "|".join(f"FullyQualifiedName~{name}" for name in ROSTER["candidate_prefixes"])
    excluded = "".join(f"&FullyQualifiedName!~{name}" for name in ROSTER["control_only_cases"]["KhaozEngine.Render.Tests"])
    return f"({selection})&({eligible}){excluded}"


def candidate_failures(rows, provider):
    rules = ROSTER["parity_families"] if provider == "candidate" else []
    _, _, failures = classify(rows, rules, ROSTER["shared_shader_helpers"])
    return [{**row, "outcome": "Failed"} for row in failures]


def device_receipts(directory, provider, tier, qualification, rows, problems):
    records = {}
    locations = {}
    for row in rows:
        for pid in row["hosts"]:
            locations.setdefault((row["assembly"], pid), set()).add(Path(row["codebase"]).parent)

    for path in sorted(directory.glob("*.device.json")):
        assembly, pid = path.name.removesuffix(".device.json").rsplit("-", 1)
        key = (assembly, pid)
        proof = json.loads(path.read_text())
        records[key] = proof
        if assembly not in ROSTER["gpu_hosts"]:
            problems.append("CONTROL_ONLY_HOST_INSTRUMENTED")
        if (proof["provider"], proof["device"]) != PROVIDERS[provider]:
            problems.append("PROVIDER_SUBSTITUTION")
        if not proof["adapter"] or not proof["deviceClass"] or proof["fault"]:
            problems.append("METAL_DEVICE_UNHEALTHY")
        if (not proof["apiValidationRequested"] or proof["shaderValidationRequested"] != (tier == "deep")
                or proof["captureRequested"] != (tier == "capture")
                or proof["validationClass"] != ("Capture" if tier == "capture" else "Validation")):
            problems.append("METAL_TIER_MISMATCH")
        if qualification is not None:
            bases = locations.get(key, set())
            if len(bases) != 1:
                problems.append("NATIVE_TEST_OUTPUT_UNPROVEN")
            else:
                problems.extend(check_loaded(qualification, host_library(next(iter(bases)), qualification["rid"]),
                                             proof.get("native")))
    return records


def receipt(provider, directory, results, discovery, tier, scope, qualification):
    expected = discoveries(discovery)
    rows = list(result_rows(sorted(results.glob("*.trx")), prefix="KE_METAL"))
    census = reconcile(expected, rows)
    totals = Counter(row["outcome"] for row in rows)
    problems = []
    if not expected or not (totals["Passed"] or totals["Failed"]):
        problems.append("EMPTY_SELECTION")
    if any(census.values()):
        problems.append("TEST_CENSUS_MISMATCH")

    instrumented = {row["assembly"] for row in rows} & set(ROSTER["gpu_hosts"])
    devices = device_receipts(directory, provider, tier, qualification, rows, problems)
    if instrumented - {assembly for assembly, _ in devices}:
        problems.append("METAL_DEVICE_PROOF_MISSING")
    census_hosts = {assembly for assembly, _, _, _ in expected} & set(ROSTER["gpu_hosts"])
    if instrumented != census_hosts:
        problems.append("METAL_HOST_CENSUS_MISMATCH")
    executed = [row for row in rows if row["outcome"] in {"Passed", "Failed"}]
    unproven = [row["test"] for row in executed if row["assembly"] in instrumented and
                (len(row["hosts"]) != 1 or (row["assembly"], row["hosts"][0]) not in devices)]
    if unproven:
        problems.append("METAL_RESULT_HOST_UNPROVEN")

    outcomes = {}
    for row in rows:
        outcomes.setdefault((row["assembly"], row["method"]), []).append(row["outcome"])
    anchors = set(map(tuple, ROSTER["positive"]))
    if provider == "candidate":
        anchors.update(map(tuple, ROSTER["candidate_positive"]))
    required = set(map(tuple, ROSTER["required"].get(scope, []))) | (anchors & outcomes.keys())
    required.update(map(tuple, ROSTER[f"{provider}_required"].get(scope, [])))
    missing = sorted(key for key in required if key not in outcomes or set(outcomes[key]) - {"Passed", "Failed"}
                     or (key in anchors and set(outcomes[key]) != {"Passed"}))
    if missing:
        problems.append("REQUIRED_METAL_ORACLE_MISSING")
    dormant = [row["test"] for row in rows if (row["assembly"], row["method"]) in required
               and row["outcome"] == "Passed" and re.search(r"(?im)^\s*dormant:", row["reason"])]
    if dormant:
        problems.append("REQUIRED_METAL_ORACLE_DORMANT")

    failures = candidate_failures(rows, provider)
    capability = {rule["reason"]: rule["capability"] for rule in ROSTER["unsupported"]}
    hosts = {(row["assembly"], row["case_id"]): row["hosts"] for row in rows}
    for row in failures:
        boundary = row["first_refusal"]
        feature = capability.get(boundary.get("reason")) if boundary else None
        pid = hosts[row["assembly"], row["case_id"]]
        device = devices.get((row["assembly"], pid[0])) if len(pid) == 1 else None
        if provider == "candidate" and feature and device and device[feature] is False:
            row["unsupported_proof"] = {"capability": feature, "observed": False, "host": pid[0],
                                        "adapter": device["adapter"], "device_class": device["deviceClass"]}
    if provider == "candidate" and totals["NotExecuted"]:
        problems.append("UNPROVEN_CANDIDATE_SKIP")
    if totals["Failed"]:
        problems.append("METAL_CASE_FAILED")
    if any(outcome not in {"Passed", "Failed", "NotExecuted"} for outcome in totals):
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
            "devices": [{"assembly": assembly, "pid": pid, **proof} for (assembly, pid), proof in devices.items()],
            "case_failures": failures, "control_only_hosts": sorted(set(ROSTER["control_only_hosts"]) &
                {row["assembly"] for row in rows}),
            "control_only_cases": ROSTER["control_only_cases"],
            "control_only_executed": [{"assembly": row["assembly"], "test": row["test"], "outcome": row["outcome"]}
                                      for row in control_only],
            "skipped": [{"assembly": row["assembly"], "test": row["test"], "reason": row["reason"]}
                        for row in rows if row["outcome"] == "NotExecuted"],
            "problems": sorted(set(problems))}
