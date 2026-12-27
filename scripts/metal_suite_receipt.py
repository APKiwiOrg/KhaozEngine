"""Reconcile Metal test processes, per-case refusals and qualified native images."""

from collections import Counter, defaultdict
import json
from pathlib import Path
import re

from gpu_suite_stage import check_loaded, host_library
from metal_suite_contracts import classify_contracts
from vulkan_suite_attribution import classify
from vulkan_suite_results import discoveries, reconcile, result_rows

ROSTER = json.loads(Path(__file__).with_name("metal-suite-roster.json").read_text())
PROVIDERS = {"control": ("MetalBackendProvider", "MetalGpuDevice"), "candidate": ("CppMetalProvider", "CppMetalDevice")}
DEVICE_DIAGNOSTICS = {"control": "MetalGpuDevice", "candidate": "CppMetalDevice"}
OPEN_FIELDS = ("device", "adapter", "deviceClass", "appleFamily", "validationClass",
               "apiValidationRequested", "shaderValidationRequested", "captureRequested")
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


def read_validation_recording(path, problems):
    events, losses = {}, []
    lines = path.read_text().splitlines() if path.is_file() else []
    if not any(line.strip() for line in lines):
        problems.append("METAL_VALIDATION_LOG_MISSING")
        return events, losses

    try:
        for line in filter(str.strip, lines):
            record = json.loads(line)
            category, level, message = record["category"], record["level"], record["message"]
            if category == "MetalDeviceLossLatch" and level in {"Error", "Fatal"}:
                losses.append(message)
            if (category == "MetalValidationLogHost" or category in DEVICE_DIAGNOSTICS.values()) and message.startswith("{"):
                event = json.loads(message)
                if category == "MetalValidationLogHost":
                    event_id = event["id"]
                elif event.get("purpose") == "device-open":
                    event_id = event["data"]["id"]
                else:
                    continue
                if not isinstance(event_id, str) or not event_id or event_id in events:
                    raise ValueError("Invalid or duplicate Metal validation event identifier")
                events[event_id] = (category, event)
    except (AttributeError, KeyError, TypeError, ValueError):
        problems.append("METAL_VALIDATION_LOG_INVALID")
    return events, losses


def recorded_event(events, event_id, purpose, data):
    return isinstance(event_id, str) and events.pop(event_id, None) == (
        "MetalValidationLogHost", {"id": event_id, "purpose": purpose, "data": data})


def recorded_device_open(events, provider, device):
    event_id = device.get("openEvent")
    expected = {field: device.get(field) for field in OPEN_FIELDS}
    expected.update(id=event_id, fault=device.get("openFault"))
    return isinstance(event_id, str) and events.get(event_id) == (
        DEVICE_DIAGNOSTICS[provider], {"purpose": "device-open", "data": expected})


def check_recording_status(path, validation_event, problems):
    try:
        status = json.loads(path.read_text())
    except (OSError, ValueError):
        status = None
    if (not isinstance(status, dict) or "validationEvent" not in status
            or status["validationEvent"] != validation_event or type(status.get("writeFailed")) is not bool):
        problems.append("METAL_VALIDATION_RECORDING_UNPROVEN")
    elif status["writeFailed"]:
        problems.append("METAL_VALIDATION_RECORDING_FAILED")


def host_receipts(directory, provider, qualification, rows, problems):
    records, recordings, losses = {}, {}, []
    locations = defaultdict(set)
    for row in rows:
        for pid in row["hosts"]:
            locations[row["assembly"], pid].add(Path(row["codebase"]).parent)

    for path in sorted(directory.glob("*.host.json")):
        assembly, pid = path.name.removesuffix(".host.json").rsplit("-", 1)
        key = (assembly, pid)
        proof = json.loads(path.read_text())
        records[key] = proof
        events, host_losses = read_validation_recording(directory / f"{assembly}-{pid}.validation.jsonl", problems)
        recordings[key] = events
        losses.extend(host_losses)
        if assembly not in instrumented_hosts(provider):
            problems.append("CONTROL_ONLY_HOST_INSTRUMENTED")
        if proof["provider"] != PROVIDERS[provider][0]:
            problems.append("PROVIDER_SUBSTITUTION")
        if proof.get("renderer") != "managed":
            problems.append("COMPARISON_RENDERER_MISMATCH")
        host_event = {"assembly": assembly, "pid": int(pid), "provider": proof["provider"]}
        if proof.get("validationSink") is not True or not recorded_event(
                events, proof.get("validationEvent"), "host", host_event):
            problems.append("METAL_VALIDATION_SINK_UNPROVEN")
        check_recording_status(directory / f"{assembly}-{pid}.validation-status.json",
                               proof.get("validationEvent"), problems)
        if qualification is not None:
            bases = locations[key]
            if len(bases) != 1:
                problems.append("NATIVE_TEST_OUTPUT_UNPROVEN")
            else:
                problems.extend(check_loaded(qualification, host_library(next(iter(bases)), qualification["rid"]),
                                             proof.get("native")))
    return records, recordings, losses


def classify_device_class(device_class):
    if not device_class:
        return "Driver"
    if "Capture" in device_class:
        return "Capture"
    if "MTLGPUDebugDevice" in device_class or "SVDevice" in device_class:
        return "ShaderValidation"
    if "Debug" in device_class:
        return "Debug"
    return "Driver"


def check_case_device(device, provider, tier, problems):
    if device["device"] != PROVIDERS[provider][1]:
        problems.append("PROVIDER_SUBSTITUTION")
    if not device["adapter"] or not device["deviceClass"] or device["fault"] or device.get("openFault"):
        problems.append("METAL_DEVICE_UNHEALTHY")
    held_class = classify_device_class(device["deviceClass"])
    if (not device["apiValidationRequested"] or device["shaderValidationRequested"] != (tier == "deep")
            or device["captureRequested"] != (tier == "capture")
            or device["validationClass"] != held_class
            or held_class != ("Capture" if tier == "capture" else "Debug")):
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


def case_evidence(executed, hosts, recordings, provider, tier, required, problems):
    device_free, unproven, proofs = [], [], {}
    verified = set()
    for row in executed:
        identity = (row["assembly"], row["method"])
        if row["assembly"] not in instrumented_hosts(provider):
            continue
        host = (row["assembly"], row["hosts"][0]) if len(row["hosts"]) == 1 else None
        if host not in hosts:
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
            previous_problems = len(problems)
            if proof.get("sink") is not True or not recorded_event(
                    recordings[host], proof.get("validationEvent"), "case", devices):
                problems.append("METAL_VALIDATION_SINK_UNPROVEN")
            if not devices:
                problems.append("METAL_CASE_DEVICE_UNPROVEN")
            for device in devices:
                if not recorded_device_open(recordings[host], provider, device):
                    problems.append("METAL_BACKEND_DIAGNOSTICS_UNPROVEN")
                check_case_device(device, provider, tier, problems)
            key = row["assembly"], row["case_id"]
            proofs[key] = devices
            if devices and len(problems) == previous_problems:
                verified.add(key)
    if unproven:
        problems.append("METAL_RESULT_HOST_UNPROVEN")
    return proofs, device_free, unproven, verified


def timestamp_skips(rows, devices):
    """The skipped timestamp cases of a run whose own devices all report no timestamps."""
    observed = [device for devices_of_case in devices.values() for device in devices_of_case]
    if not observed or any(device.get("timestamps") is not False for device in observed):
        return []
    return [row for row in rows if row["outcome"] == "NotExecuted"
            and row["method"] in ROSTER["timestamp_cases"].get(row["assembly"], [])]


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

    hosts, recordings, loss = host_receipts(directory, provider, qualification, rows, problems)
    expected_hosts = {assembly for assembly, _, _, _ in expected} & instrumented_hosts(provider)
    if expected_hosts - {assembly for assembly, _ in hosts}:
        problems.append("METAL_HOST_PROOF_MISSING")

    required, missing = required_oracles(provider, scope, rows, expected)
    dormant = [row["test"] for row in rows if (row["assembly"], row["method"]) in required
               and row["outcome"] == "Passed" and re.search(r"(?im)^\s*dormant:", row["reason"])]
    if dormant:
        problems.append("REQUIRED_METAL_ORACLE_DORMANT")

    devices, device_free, unproven, verified = case_evidence(executed, hosts, recordings, provider, tier, required, problems)
    unsupported = timestamp_skips(rows, devices) if provider == "candidate" else []
    missing = [key for key in missing if key not in {(row["assembly"], row["method"]) for row in unsupported}]
    if missing:
        problems.append("REQUIRED_METAL_ORACLE_MISSING")
    failures = candidate_failures(rows, provider)
    failures, known, invalid_known = classify_contracts(provider, ROSTER, rows, failures, devices, verified)
    if invalid_known:
        problems.append("METAL_KNOWN_FAILURE_UNPROVEN")
    if provider == "candidate":
        attach_unsupported_proofs(failures, devices)
        if totals["NotExecuted"] > len(unsupported):
            problems.append("UNPROVEN_CANDIDATE_SKIP")
    if failures:
        problems.append("METAL_CASE_FAILED")
    if any(outcome not in COMPLETE | {"NotExecuted"} for outcome in totals):
        problems.append("METAL_CASE_INCOMPLETE")

    log = results / "suite-output.log"
    log_lines = log.read_text(errors="replace").splitlines() if log.is_file() else []
    loss.extend(line for line in log_lines if re.search(r"\[(?:ERROR|FATAL)\].*\[MetalDeviceLossLatch\]", line))
    if loss:
        problems.append("METAL_DEVICE_LOSS")
    if not any(line.strip() for line in log_lines):
        problems.append("METAL_VALIDATION_LOG_MISSING")

    control_only = [row for row in rows if any(
        f".{name}." in f".{row['method']}." for name in ROSTER["control_only_cases"].get(row["assembly"], []))]
    if provider == "candidate" and control_only:
        problems.append("CONTROL_ONLY_CASE_ON_CANDIDATE")

    for case in known:
        totals[case["transport_outcome"]] -= 1
        totals["KnownFailure"] += 1
    return {"provider": provider, "tier": tier, "scope": scope, "native": qualification, "expected": sum(expected.values()),
            "executed": len(executed), "outcomes": dict(+totals), "census": census, "required": sorted(required),
            "missing": missing, "dormant": dormant, "unproven": unproven, "device_loss": loss,
            "hosts": [{"assembly": assembly, "pid": pid, **proof} for (assembly, pid), proof in hosts.items()],
            "devices": [{"assembly": assembly, "case_id": case_id, "observations": observed}
                        for (assembly, case_id), observed in devices.items()],
            "device_free_cases": device_free, "case_failures": failures, "known_control_failures": known,
            "stock_hosts": sorted(set(ROSTER["stock_hosts"]) & {row["assembly"] for row in rows}),
            "control_only_cases": ROSTER["control_only_cases"],
            "control_only_executed": [{"assembly": row["assembly"], "test": row["test"], "outcome": row["outcome"]}
                                      for row in control_only],
            "skipped": [{"assembly": row["assembly"], "test": row["test"], "reason": row["reason"]}
                        for row in rows if row["outcome"] == "NotExecuted"],
            "problems": sorted(set(problems))}
