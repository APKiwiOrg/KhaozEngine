"""Checks on recorded traces, costing and approved campaign windows."""

from collections import Counter, defaultdict
import math
import statistics
import struct

from campaign import KEYS, parse_ref


class EvidenceError(ValueError):
    def __init__(self, reason, detail):
        super().__init__(detail)
        self.reason = reason


def require(condition, reason, detail):
    if not condition:
        raise EvidenceError(reason, detail)


def campaign_key(record):
    return tuple(record[field] for field in KEYS)


def approval_entries(document, head, recipes):
    require(document["sha"] == head and document["recipe_sha256"] == recipes,
            "wrong_fixture", "The approval source or recipe digests differ from the selected checkout")
    entries = document["campaigns"]
    seen = set()
    for entry in entries:
        key = campaign_key(entry)
        require(type(entry["samples"]) is int and type(entry["windows"]) is int and 1 <= entry["windows"] <= 999,
                "wrong_fixture", "Approval requires integer samples and window counts")
        parse_ref("refs/heads/m3-campaign/" + "/".join(map(str, key)) + "/w1")
        require(key not in seen, "wrong_fixture", f"The approval repeats {key}")
        seen.add(key)
    return entries


def approved_runs(workload, entries, runs):
    expected = Counter((campaign_key(entry), window) for entry in entries if entry["workload"] == workload
                       for window in range(1, entry["windows"] + 1))
    selected = [run for run in runs if run.campaign["workload"] == workload]
    observed = Counter((campaign_key(run.campaign), run.campaign["window"]) for run in selected)
    require(expected and expected == observed, "missing_campaign",
            f"{workload}: missing windows {list((expected - observed).elements())}, "
            f"unapproved or duplicate windows {list((observed - expected).elements())}")
    return selected


def trace_recipe_ticks(recipe):
    magic, schema, count = struct.unpack_from("<4sII", recipe)
    require(magic == b"KJFX" and schema in (1, 2) and count > 0,
            "wrong_fixture", "The native trace recipe header is invalid")
    sizes = {1: 37, 2: 4, 3: 4, 4: 16, 5: 24, 6: 8, 7: 12, 8: 12, 9: 28, 10: 36, 11: 4, 12: 0}
    cursor, ticks, advances = 12, 0, 0
    for _ in range(count):
        require(cursor < len(recipe), "wrong_fixture", "The native trace recipe is truncated")
        tag = recipe[cursor]
        cursor += 1
        if tag == 13 and schema == 2:
            vertices, = struct.unpack_from("<I", recipe, cursor + 16)
            require(4 <= vertices <= 65535, "wrong_fixture", "The native trace recipe hull is invalid")
            cursor += 20 + vertices * 12
        else:
            require(tag in sizes, "wrong_fixture", "The native trace recipe operation is invalid")
            cursor += sizes[tag]
        if tag == 11:
            advances += 1
        if tag == 12:
            ticks += 1
            require(ticks == advances, "wrong_fixture", "A trace sample must follow each advance")
    require(cursor == len(recipe) and tag == 12 and ticks > 0, "wrong_fixture", "The recipe has no complete tick inventory")
    return ticks


def verify_trace(trace, expected, restore_tick):
    ticks = trace["Ticks"]
    require(len(ticks) == expected and all(row["Tick"] == i and row["Fields"] for i, row in enumerate(ticks, 1)),
            "missing_tests", f"The trace needs {expected} ordered ticks with fields")
    require("RestoredTick" in trace and trace["RestoredTick"] == restore_tick,
            "missing_tests", f"The trace did not demonstrate restore at {restore_tick}")
    return ticks


def nonnegative(row, fields, reason):
    require(all(type(row.get(field)) in (int, float) and math.isfinite(row[field]) and row[field] >= 0 for field in fields),
            reason, f"Missing or invalid metrics: {', '.join(fields)}")


def timing(values):
    values = sorted(values)
    return {"median": statistics.median(values), "p95": values[(95 * len(values) + 99) // 100 - 1]}


PHASES = ("commandsTicks", "stepAndBackendCopyTicks", "controllerAndQueryTicks", "resultCopyTicks", "orderingTicks")
WINDOW = ("wallTicks", "callerCpuNanoseconds", "processCpuNanoseconds", "callerManagedBytes", "processManagedBytes")
NATIVE = (
    "updates", "captures", "abiCopies", "publishes", "shapeCooks",
    "updateNanoseconds", "captureNanoseconds", "copyNanoseconds", "publishNanoseconds", "cookNanoseconds",
    "joltAllocations", "joltBytes", "bridgeAllocations", "bridgeBytes", "arenaRequests", "arenaBytes",
    "managedCopyTicks", "proofPublicationTicks",
)
BACKENDS = ("Bepu", "Jolt")
WORKLOADS = ("tile", "active-dynamics")


def unmanaged(row, backend):
    status = row.get("unmanaged", {})
    if backend == "Jolt":
        require(status.get("kind") == "observed" and isinstance(row.get("native"), dict),
                "missing_attribution", "Jolt native counters are absent")
        nonnegative(row["native"], NATIVE, "missing_attribution")
    else:
        require(status.get("kind") == "not-applicable" and status.get("reason") and row.get("native") is None,
                "missing_attribution", "Bepu must explain the unavailable unmanaged counters")


def physics_schedule(rows, samples, warm):
    expected = [(case, BACKENDS[(offset + ordinal) % 2], warm + offset)
                for case in WORKLOADS for offset in range(samples) for ordinal in range(2)]
    require([(row["case"], row["backend"], row["tick"]) for row in rows] == expected,
            "missing_attribution", f"The physics pass needs exactly {len(expected)} approved case/backend/tick samples")


def physics_attribution(result, samples, warm=120):
    rows = result["attributionSamples"]
    physics_schedule(rows, samples, warm)
    grouped = defaultdict(list)
    for row in rows:
        backend = row["backend"]
        nonnegative(row, PHASES, "missing_attribution")
        nonnegative(row["cost"], WINDOW, "missing_attribution")
        unmanaged(row, backend)
        if backend == "Jolt":
            nonnegative(row["cost"], ("nativeAllocatedBytes",), "missing_attribution")
            require("workerCpuNanoseconds" in row["cost"], "missing_attribution", "Worker CPU status is absent")
            if row["cost"]["workerCpuNanoseconds"] is not None:
                nonnegative(row["cost"], ("workerCpuNanoseconds",), "missing_attribution")
        grouped[(row["case"], backend)].append(row)
    cold = result["coldWork"]
    require(Counter((row["case"], row["backend"]) for row in cold) ==
            Counter((case, backend) for case in WORKLOADS for backend in BACKENDS),
            "missing_attribution", "Cold cooking needs one row for each case and backend")
    for row in cold:
        nonnegative(row.get("cost") or {}, WINDOW, "missing_attribution")
        unmanaged(row, row["backend"])
    require(Counter(row["backend"] for row in result["firstUse"]) == Counter(BACKENDS),
            "missing_attribution", "First-use costs must cover both backends")
    for row in result["firstUse"]:
        nonnegative(row["cost"], WINDOW, "missing_attribution")
    details = {}
    for (case, backend), samples_by_backend in grouped.items():
        phases = {phase: timing(row[phase] for row in samples_by_backend) for phase in PHASES}
        costs = {key: timing(row["cost"][key] for row in samples_by_backend) for key in WINDOW}
        detail = {"phases": phases, "cost": costs, "unmanaged": samples_by_backend[0]["unmanaged"]}
        if backend == "Jolt":
            detail["native"] = {key: timing(row["native"][key] for row in samples_by_backend) for key in NATIVE}
            workers = [row["cost"]["workerCpuNanoseconds"] for row in samples_by_backend
                       if row["cost"]["workerCpuNanoseconds"] is not None]
            detail["cost"].update({
                "nativeAllocatedBytes": timing(row["cost"]["nativeAllocatedBytes"] for row in samples_by_backend),
                "workerCpuNanoseconds": timing(workers) if workers else None,
                "workerCpuUnavailable": len(samples_by_backend) - len(workers),
            })
        details[f"{case}/{backend}"] = detail
    return details


def reference_endpoint_refusal(row):
    if row["rateHz"] != 60 or row["phase"] != "handoff" or row["control"] != "mixed":
        return False
    if row["handoffReferenceCertified"] is False:
        return row["refusal"] == "ReferenceTransferRefused"
    gate = (row.get("displayProof") or {}).get("rejectedGate") or {}
    return (row["handoffReferenceCertified"] is True and row["refusal"] == "ExcessStrain"
            and row["handoffPreservedSurface"] is True and gate.get("field") == "VisibleMaterialStrain"
            and gate.get("ordinal") == 385)


def cloth_controls(result):
    sizes = (1, 2, 4, 8, 16, 32)
    require(result["ownerOutfit"] == "two-support" and result["otherWearersOutfit"] == "layered",
            "wrong_fixture", "R39 requires a two-support owner with layered peers")
    require(tuple(result["wearerSearch"]) == sizes, "missing_tests", "The untimed wearer search is incomplete")
    layered = result["layeredBindControls"]
    require(Counter((row["rateHz"], row["cohortWearers"], row["frame"]) for row in layered) ==
            Counter((rate, size, 0) for rate in (144, 60) for size in sizes),
            "missing_tests", "The layered frame-zero controls are incomplete")
    mixed = [row for row in result["observations"] if row["control"] == "mixed"]
    expected = Counter((rate, size, phase) for rate in (144, 60) for size in sizes
                       for phase in ("steady", "handoff", "replacement"))
    require(Counter((row["rateHz"], row["posedWearers"], row["phase"]) for row in mixed) == expected,
            "missing_tests", "The untimed cloth crowd phase grid is incomplete")
    endpoints = [row for row in mixed if row["rateHz"] == 60 and row["phase"] == "handoff"]
    require(all(reference_endpoint_refusal(row) for row in endpoints),
            "wrong_fixture", "R38 needs the 60 Hz reference endpoint refusal")
    return {"ownerOutfit": result["ownerOutfit"], "layeredPeersAt32": 31, "wearerSearch": sizes,
            "phases": mixed, "referenceEndpointRefusals": endpoints, "layeredFrameZero": layered}


def cloth_score(result, samples):
    require(result["wholeWindowAvailable"] and not result["unavailablePhases"],
            "missing_cost_window", " ".join(result["unavailablePhases"]) or "Full renderer preparation is absent")
    groups = defaultdict(dict)
    def key(row, cohort, wearers):
        return row["rateHz"], row[cohort], row["frame"], row["phase"], row[wearers]

    sample_keys = {key(row, "cohort", "wearers"): row["window"] for row in result["samples"]}
    require(len(sample_keys) == len(result["samples"]), "wrong_fixture", "Cloth samples repeat a frame")
    expected_samples = {}
    observations = result["observations"]
    grid = Counter((row["rateHz"], row["control"]) for row in observations)
    require(grid == {(rate, cohort): samples for rate in (144, 60)
                     for cohort in ("single-cape", "body-only", "full-fallback", "mixed")},
            "missing_tests", "Cloth observations differ from the approved rates, cohorts and counts")
    for row in observations:
        rate, frame, phase = (row[key_name] for key_name in ("rateHz", "frame", "phase"))
        control = row["control"]
        rejected = row["refusal"] is not None or (row["replacementProof"] or {}).get("status", "None") != "None"
        if not rejected:
            expected_samples[key(row, "control", "posedWearers")] = row["window"]
        if control != "single-cape":
            require(row["posedWearers"] == 32, "wrong_fixture", "The crowd needs 32 active wearers")
            group = (rate, frame, phase)
            require(control not in groups[group], "wrong_fixture", "The cloth comparison repeats a cohort frame")
            groups[group][control] = row
    require(sample_keys == expected_samples, "wrong_fixture", "Cloth samples differ from accepted observations")
    require(Counter(rate for rate, _, _ in groups) == {144: samples, 60: samples},
            "missing_tests", "The cloth comparison does not cover the approved frames at both rates")
    added, marginal = defaultdict(list), defaultdict(list)
    excluded = []
    for (rate, frame, phase), peers in groups.items():
        require(peers.keys() == {"body-only", "full-fallback", "mixed"}
                and len({row["digest"] for row in peers.values()}) == 1,
                "wrong_fixture", f"{rate} Hz frame {frame}: cloth baselines do not match")
        mixed = peers["mixed"]
        if reference_endpoint_refusal(mixed):
            excluded.append((rate, frame, phase))
            continue
        require(all((rate, cohort, frame, phase, 32) in expected_samples for cohort in peers),
                "missing_tests", f"{rate} Hz frame {frame}: a required candidate or baseline refused")
        require(mixed["swingWearers"] == 15 and mixed["heldWearers"] == 16,
                "wrong_fixture", "The scored cloth cohort does not preserve the 1/15/16 mix")
        for row in peers.values():
            nonnegative(row["window"], ("callerCpuNanoseconds", "callerManagedBytes", "processManagedBytes"),
                        "missing_cost_window")
        require(mixed["window"]["callerManagedBytes"] == mixed["window"]["processManagedBytes"] == 0,
                "cloth_budget", f"{rate} Hz frame {frame}: warm cloth preparation allocated managed bytes")
        cpu = mixed["window"]["callerCpuNanoseconds"]
        added[(rate, phase)].append(cpu - peers["body-only"]["window"]["callerCpuNanoseconds"])
        marginal[(rate, phase)].append(cpu - peers["full-fallback"]["window"]["callerCpuNanoseconds"])
    expected_phases = {(rate, phase) for rate in (144, 60) for phase in ("steady", "handoff", "replacement")}
    require(set(added) | {(rate, phase) for rate, _, phase in excluded} == expected_phases,
            "missing_tests", "Cloth observations omit a measured or R38 reference-refusal phase")
    summary = {}
    for (rate, phase), values in sorted(added.items()):
        full = timing(values)
        tail = timing(marginal[(rate, phase)])
        require(full["median"] <= 2_000_000 and (phase == "replacement" or full["p95"] <= 2_000_000),
                "cloth_budget", f"{rate} Hz {phase}: added CPU exceeds the 2 ms qualification budget")
        summary[f"{rate}/{phase}"] = {"addedCpuNanoseconds": full, "marginalCpuNanoseconds": tail}
    return {"phases": summary, "referenceEndpointExclusions": excluded}
