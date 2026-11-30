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
    physics_pairs = defaultdict(set)
    for entry in entries:
        key = campaign_key(entry)
        require(type(entry["samples"]) is int and type(entry["windows"]) is int and 1 <= entry["windows"] <= 999,
                "wrong_fixture", "Approval requires integer samples and window counts")
        parse_ref("refs/heads/m3-campaign/" + "/".join(map(str, key)) + "/w1")
        require(key not in seen, "wrong_fixture", f"The approval repeats {key}")
        seen.add(key)
        if entry["workload"] == "physics":
            for window in range(1, entry["windows"] + 1):
                pair = (entry["host"], entry["samples"], window)
                variant = entry["determinism"]
                require(variant not in physics_pairs[pair], "wrong_fixture", f"Approval overlaps physics pair {pair} {variant}")
                physics_pairs[pair].add(variant)
    for pair, variants in physics_pairs.items():
        require(variants == {"on", "off"}, "missing_campaign", f"Approval must pair both flags at {pair}")
    return entries


def approved_windows(workload, entries):
    return Counter((campaign_key(entry), window) for entry in entries if entry["workload"] == workload
                   for window in range(1, entry["windows"] + 1))


def campaign_window(run):
    return campaign_key(run.campaign), run.campaign["window"]


def approved_runs(workload, entries, runs):
    selected = [run for run in runs if run.campaign["workload"] == workload]
    expected = approved_windows(workload, entries)
    observed = Counter(map(campaign_window, selected))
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
    sizes = WEARER_RUNGS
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


WEARER_RUNGS = (1, 2, 4, 8, 16, 32)
CLOTH_RATES = (144, 60)
CLOTH_CONTROLS = ("body-only", "full-fallback", "mixed")
CLOTH_PHASES = ("steady", "handoff", "replacement")
CLOTH_ATTRIBUTION_PHASES = ("material", "contact", "surface", "draw", "transport", "unattributed")
CLOTH_CPU = ("callerCpuNanoseconds", "callerManagedBytes", "processManagedBytes")
CLOTH_NATIVE_SCOPES = ("nativeClothMaterialScopes", "nativeClothContactScopes")
VENDOR_CLOTH_SCOPES = ("collisionScopes", "solveScopes", "workerCollisionScopes", "workerSolveScopes")
VENDOR_CLOTH_CPU = ("workerCollisionCpuNanoseconds", "workerSolveCpuNanoseconds", "unattributedWorkerCpuNanoseconds")


def cloth_key(row, cohort, wearers):
    return row["rateHz"], row[cohort], row["frame"], row["phase"], row[wearers]


def cloth_refused(row):
    return row["refusal"] is not None or (row["replacementProof"] or {}).get("status", "None") != "None"


def cloth_sample_accepted(row):
    return not cloth_refused(row) and row.get("attributionRefusal") is None


def cloth_observations(result, samples, reason):
    observations = result["observations"]
    grid = Counter((row["rateHz"], row["control"], row["posedWearers"]) for row in observations)
    expected = {(rate, control, wearers): samples for rate in CLOTH_RATES
                for wearers in WEARER_RUNGS for control in CLOTH_CONTROLS}
    expected.update({(rate, "single-cape", 1): samples for rate in CLOTH_RATES})
    require(grid == expected, reason, "Cloth observations differ from the approved rates, cohorts and counts")
    frames = {cloth_key(row, "control", "posedWearers"): row for row in observations}
    require(len(frames) == len(observations), reason, "Cloth observations repeat a frame")
    return frames


def cloth_samples(result, observations, reason):
    measured = {cloth_key(row, "cohort", "wearers"): (row.get("fixedSteps"), row.get("window"))
                for row in result["samples"]}
    require(len(measured) == len(result["samples"]), reason, "Cloth samples repeat a frame")
    accepted = {key: (row.get("fixedSteps"), row["window"]) for key, row in observations.items()
                if cloth_sample_accepted(row)}
    require(measured == accepted, reason, "Cloth samples differ from accepted observations")


def cloth_metrics(row, fields, optional=()):
    def measured(value):
        return type(value) is int and value >= 0

    return (isinstance(row, dict) and all(measured(row.get(key)) for key in fields)
            and all(key in row and (row[key] is None or measured(row[key])) for key in optional))


def verify_cloth_payload(row):
    window = row.get("window")
    require(cloth_metrics(window, ("start", "end", *CLOTH_CPU)) and window["end"] >= window["start"],
            "missing_attribution", "An accepted cloth frame lacks its measured window")
    phases = row.get("phaseTotals")
    require(isinstance(phases, list) and len(phases) == len(CLOTH_ATTRIBUTION_PHASES)
            and all(cloth_metrics(total, ("exclusiveWallTicks", "switchCount"))
                    and isinstance(total.get("phase"), str) for total in phases)
            and {total["phase"] for total in phases} == set(CLOTH_ATTRIBUTION_PHASES),
            "missing_attribution", "An accepted cloth frame lacks the six measured phase totals")
    native = row.get("nativeWork")
    require(cloth_metrics(native, NATIVE + CLOTH_NATIVE_SCOPES, ("workerCpuNanoseconds",))
            and cloth_metrics(native.get("vendorClothPhases"), VENDOR_CLOTH_SCOPES, VENDOR_CLOTH_CPU),
            "missing_attribution", "An accepted cloth frame lacks its native work counters")


def cloth_attribution(scoring, attribution, samples):
    other = cloth_observations(attribution, samples, "missing_attribution")
    same = cloth_observations(scoring, samples, "missing_tests")
    require(other.keys() == same.keys() and all(row["digest"] == same[key]["digest"] for key, row in other.items()),
            "missing_attribution", "The cloth attribution pass differs from the scoring frame identities")
    for row in other.values():
        refusal = row.get("attributionRefusal")
        require(refusal is None or (isinstance(refusal, dict) and refusal.get("reason") == "SwitchCountOverflow"
                                   and refusal.get("phase") in CLOTH_ATTRIBUTION_PHASES),
                "missing_attribution", "A cloth trace refusal lacks its reason or phase")
        if cloth_sample_accepted(row):
            verify_cloth_payload(row)
    cloth_samples(attribution, other, "missing_attribution")
    accepted = {key for key, row in other.items() if cloth_sample_accepted(row)}
    return cloth_coverage(same, accepted, other.keys() - accepted)


def cloth_coverage(scoring, accepted=frozenset(), refused=frozenset()):
    scoring_accepted = {key for key, row in scoring.items() if cloth_sample_accepted(row)}
    attributable = scoring_accepted & accepted
    missing = scoring_accepted - attributable
    groups = defaultdict(lambda: dict(scoring_accepted=0, attributable=0, refused=0, missing=0))
    for rate, control, frame, phase, wearers in sorted(scoring):
        key = rate, control, frame, phase, wearers
        group = groups[f"{rate}/{control}/{wearers}/{phase}"]
        group["scoring_accepted"] += key in scoring_accepted
        group["attributable"] += key in attributable
        group["refused"] += key in refused
        group["missing"] += key in missing
    return {
        "scoring_accepted_frames": sorted(map(list, scoring_accepted)),
        "scoring_refused_frames": sorted(map(list, scoring.keys() - scoring_accepted)),
        "attribution_accepted_frames": sorted(map(list, accepted)),
        "attributable_frames": sorted(map(list, attributable)),
        "refused_frames": sorted(map(list, refused)),
        "missing_frames": sorted(map(list, missing)),
        "by_group": dict(groups),
    }


def cloth_score(result, samples):
    require(result["pass"] == "scoring" and not result["fallbackHostProbes"],
            "wrong_build", "Cloth CPU and allocation grading requires a probe-free scoring pass")
    require(tuple(result["wearerSearch"]) == WEARER_RUNGS, "missing_tests", "The timed wearer search is incomplete")
    frames = cloth_observations(result, samples, "missing_tests")
    observations = frames.values()
    require(all(row.get(field) is None for row in observations
                for field in ("nativeWork", "phaseTotals", "attributionRefusal")),
            "wrong_build", "The cloth scoring observations contain attribution")
    cloth_samples(result, frames, "wrong_fixture")

    groups = defaultdict(dict)
    single = defaultdict(list)
    screen_refusals = defaultdict(list)
    for row in observations:
        rate, control, frame, phase, wearers = cloth_key(row, "control", "posedWearers")
        if control == "single-cape":
            if cloth_refused(row):
                screen_refusals[rate].append(frame)
                continue
            nonnegative(row["window"] or {}, CLOTH_CPU, "missing_cost_window")
            single[rate].append(row["window"]["callerCpuNanoseconds"])
            continue
        group = groups[(wearers, rate, frame, phase)]
        require(control not in group, "wrong_fixture", "The cloth comparison repeats a cohort frame")
        group[control] = row

    rungs = {}
    for wearers in WEARER_RUNGS:
        frames = {(rate, frame, phase): peers for (size, rate, frame, phase), peers in groups.items() if size == wearers}
        rungs[str(wearers)] = score_cloth_rung(wearers, frames)
    passes = [wearers for wearers in WEARER_RUNGS if rungs[str(wearers)]["status"] == "Pass"]
    highest = max(passes, default=0)
    neighbor = next((size for size in WEARER_RUNGS if size > highest), None)
    screen = {str(rate): {
        "status": "Hold" if screen_refusals[rate] else "Pass",
        "refused": sorted(screen_refusals[rate]),
        "accepted": len(single[rate]),
        "callerCpuNanoseconds": timing(single[rate]) if single[rate] else None,
    } for rate in CLOTH_RATES}
    return {"rungs": rungs, "singleCape": screen, "highestPassingWearers": highest,
            "firstFailingNeighbor": neighbor, "searchCeiling": WEARER_RUNGS[-1]}


def score_cloth_rung(wearers, frames):
    added, marginal = defaultdict(list), defaultdict(list)
    excluded, failures = [], []
    allocations = defaultdict(lambda: defaultdict(lambda: defaultdict(list)))
    refused = defaultdict(list)
    reference_exclusions = defaultdict(list)
    budget = min(16, max(1, wearers // 2))
    for (rate, frame, phase), peers in frames.items():
        location = f"{wearers} wearers, {rate} Hz frame {frame}"
        require(peers.keys() == set(CLOTH_CONTROLS) and len({row["digest"] for row in peers.values()}) == 1,
                "wrong_fixture", f"{location}: cloth baselines do not match")
        body, fallback, mixed = (peers[control] for control in CLOTH_CONTROLS)
        require(not cloth_refused(body) and not cloth_refused(fallback), "missing_tests",
                f"{location}: a required baseline refused")
        for baseline in (body, fallback):
            nonnegative(baseline["window"] or {}, CLOTH_CPU, "missing_cost_window")
        require(mixed["swingWearers"] == budget - 1 and mixed["heldWearers"] == wearers - budget,
                "wrong_fixture", f"{location}: the candidate changed the wearable mix")
        if reference_endpoint_refusal(mixed):
            excluded.append((rate, frame, phase))
            reference_exclusions[(rate, phase)].append(frame)
            continue
        if cloth_refused(mixed):
            refused[(rate, phase)].append(frame)
            failures.append(("cloth_refusal", f"{location}: candidate refused"))
            continue
        nonnegative(mixed["window"] or {}, CLOTH_CPU, "missing_cost_window")
        if mixed["window"]["callerManagedBytes"] != 0 or mixed["window"]["processManagedBytes"] != 0:
            failures.append(("cloth_budget", f"{location}: warm cloth preparation allocated managed bytes"))
        for control, row in peers.items():
            for metric in ("callerManagedBytes", "processManagedBytes"):
                allocations[(rate, phase)][control][metric].append(row["window"][metric])
        cpu = mixed["window"]["callerCpuNanoseconds"]
        added[(rate, phase)].append(cpu - body["window"]["callerCpuNanoseconds"])
        marginal[(rate, phase)].append(cpu - fallback["window"]["callerCpuNanoseconds"])
    phases = {(rate, phase) for rate in CLOTH_RATES for phase in CLOTH_PHASES}
    require({(rate, phase) for rate, _, phase in frames} == phases,
            "missing_tests", f"{wearers} wearers: cloth observations omit approved phases")
    summary = {}
    for rate, phase in sorted(phases):
        key = rate, phase
        values = added[key]
        full = timing(values) if values else None
        tail = timing(marginal[key]) if values else None
        if full and (full["median"] > 2_000_000 or (phase != "replacement" and full["p95"] > 2_000_000)):
            failures.append(("cloth_budget", f"{wearers} wearers, {rate} Hz {phase}: added caller CPU exceeds the 2 ms budget"))
        summary[f"{rate}/{phase}"] = {
            "accepted": len(values),
            "refused": sorted(refused[key]),
            "referenceEndpointExclusions": sorted(reference_exclusions[key]),
            "addedCallerCpuNanoseconds": full,
            "marginalCallerCpuNanoseconds": tail,
            "managedBytes": {control: {field: timing(samples) for field, samples in metrics.items()}
                             for control, metrics in allocations[key].items()},
        }
    reason, detail = failures[0] if failures else (None, None)
    return {"status": "Hold" if failures else "Pass", "firstFailure": detail, "firstFailureReason": reason,
            "phases": summary, "referenceEndpointExclusions": excluded}
