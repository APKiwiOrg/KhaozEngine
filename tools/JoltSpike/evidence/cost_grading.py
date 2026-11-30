"""Grade authenticated physics and cloth costs for each campaign window."""

from collections import defaultdict

from cost_evidence import COST_PROOF_ERRORS, cost_proof_error
from evidence_checks import (
    EvidenceError, cloth_attribution, cloth_coverage, cloth_observations, cloth_score,
    physics_attribution, physics_schedule, reference_endpoint_refusal, require, timing,
)


def grade_physics(passes, warm, deltas):
    matched = defaultdict(dict)
    problems, slowdowns = [], []
    for run, observed in passes:
        campaign = run.campaign
        rid, variant = campaign["host"], campaign["determinism"]
        name = f"cost-physics-{rid}-{variant}"
        if "scoring" in observed:
            try:
                scoring_name = f"{name}-scoring" if f"{name}-scoring" in run.proof else name
                proof = run.proof[scoring_name]
                score_physics_window(observed["scoring"], campaign, proof, warm, matched, slowdowns)
            except COST_PROOF_ERRORS as error:
                problems.append(cost_proof_error(error))
        try:
            require("scoring" in observed and "attribution" in observed,
                    "missing_attribution", f"{name}: the scoring and attribution pair is incomplete")
            scoring = observed["scoring"]["result"]
            attribution = observed["attribution"]["result"]
            summary = physics_attribution(attribution, campaign["samples"], warm)
            require(attribution["matched"] is True and scoring["observations"] == attribution["observations"],
                    "wrong_fixture", f"{name} window {campaign['window']}: scoring and attribution inputs differ")
            run.proof[name]["attribution_summary"] = summary
        except COST_PROOF_ERRORS as error:
            problems.append(cost_proof_error(error))
    for (rid, samples, window, case), variants in matched.items():
        if variants.keys() != {"on", "off"} or variants["on"][1] != variants["off"][1]:
            problems.append(EvidenceError("wrong_fixture",
                                          f"{rid} {case} window {window}: flag comparison inputs or hosted images differ"))
            continue
        deltas[f"{rid}/{case}/{samples}/w{window}"] = {
            field: variants["on"][0][field] - variants["off"][0][field] for field in ("median", "p95")
        }
    return [*(EvidenceError("cost_bar", detail) for detail in slowdowns), *problems]


def score_physics_window(receipt, campaign, proof, warm, matched, failures):
    rid, variant, window = (campaign[key] for key in ("host", "determinism", "window"))
    scoring = receipt["result"]
    require(scoring["matched"] is True, "wrong_fixture", f"{rid} window {window}: scoring commands differ")
    physics_schedule(scoring["scoringSamples"], campaign["samples"], warm)
    frequency = receipt["clockFrequencyHz"]
    require(type(frequency) is int and frequency > 0, "missing_attribution", "The scoring clock frequency is missing")
    observations = {(row["case"], row["backend"]): row["digest"] for row in scoring["observations"]}
    for case in ("tile", "active-dynamics"):
        require(observations.get((case, "Bepu")) and observations[(case, "Bepu")] == observations.get((case, "Jolt")),
                "wrong_fixture", f"{rid} {case}: Bepu and Jolt command digests differ")
        clocks = {}
        for backend in ("Bepu", "Jolt"):
            raw = [row["wallTicks"] for row in scoring["scoringSamples"] if row["case"] == case and row["backend"] == backend]
            require(all(type(value) is int and value >= 0 for value in raw),
                    "missing_attribution", f"{rid} {case}: invalid scoring samples")
            clocks[backend] = timing(value * 1_000_000_000 / frequency for value in raw)
        base, candidate = clocks["Bepu"], clocks["Jolt"]
        require(base["median"] > 0 and base["p95"] > 0, "missing_attribution", f"{rid} {case}: empty baseline")
        p50, p95 = candidate["median"] / base["median"], candidate["p95"] / base["p95"]
        manifest = proof["manifests"]["identity.json"]
        match_input = (observations[(case, "Jolt")], campaign["samples"], receipt["host"],
                       manifest["image"], manifest["image_version"])
        pair = matched[(rid, campaign["samples"], window, case)]
        require(variant not in pair, "wrong_fixture", f"{rid} {case} window {window}: flag pair repeats")
        pair[variant] = candidate, match_input
        proof.setdefault("scoring_summary", {})[case] = {
            "nanoseconds": clocks, "medianRatio": p50, "p95Ratio": p95,
        }
        if variant == "on" and (p50 > 1 or p95 > 1.10):
            failures.append(f"{rid} {case} window {window}: median {p50:.3f}x and p95 {p95:.3f}x Bepu")


def grade_cloth(passes):
    failures = []
    for run, observed in passes:
        rid, variant = run.campaign["host"], run.campaign["determinism"]
        name = f"cost-cloth-{rid}-{variant}"
        try:
            grade_cloth_window(run, observed, name)
        except COST_PROOF_ERRORS as error:
            failure = cost_proof_error(error)
            if getattr(run, "cost_failure", None) is None:
                run.cost_failure = {"reason": failure.reason, "detail": str(failure)}
            failures.append(failure)
    if failures:
        raise failures[0]


def grade_cloth_window(run, observed, name):
    if "scoring" not in observed:
        return
    result = observed["scoring"]["result"]
    samples = run.campaign["samples"]
    proof = run.proof[f"{name}-scoring" if f"{name}-scoring" in run.proof else name]
    require_cloth_cohort(result)
    proof["reference_endpoint_refusals"] = [
        row for row in result["observations"] if reference_endpoint_refusal(row)
    ]
    proof["proof_boundaries"] = cloth_proof_boundaries(result)
    score = cloth_score(result, samples)
    proof["scoring_summary"] = score
    coverage = cloth_coverage(cloth_observations(result, samples, "missing_tests"))
    record_cloth_coverage(proof, score, coverage)
    if "attribution" in observed:
        attribution = observed["attribution"]["result"]
        require_cloth_cohort(attribution)
        run.proof[name]["attribution_refusals"] = [
            row for row in attribution["observations"] if row.get("attributionRefusal") is not None
        ]
        coverage = cloth_attribution(result, attribution, samples)
        record_cloth_coverage(proof, score, coverage)
        proof["score"] = score
    require(not coverage["missing_frames"], "missing_attribution",
            f"{len(coverage['missing_frames'])} scoring-accepted cloth frames lack paired attribution")
    screen = next(((rate, row["refused"]) for rate, row in score["singleCape"].items() if row["refused"]), None)
    require(screen is None, "cloth_refusal",
            f"{screen[0]} Hz single-cape screen refused {len(screen[1])} frames" if screen else "")
    ceiling = score["rungs"][str(score["searchCeiling"])]
    require(ceiling["status"] == "Pass", ceiling["firstFailureReason"], ceiling["firstFailure"])
    required = proof["proof_boundaries"]["required_cpu_proof"]
    require(not required, "missing_cost_window", "Complete cloth preparation CPU proof is missing: "
            + ", ".join(f"{name} ({status})" for name, status in required.items()))


def record_cloth_coverage(proof, score, coverage):
    proof["attribution_coverage"] = coverage
    for phase, summary in score["rungs"][str(score["searchCeiling"])]["phases"].items():
        rate, name = phase.split("/")
        summary["attributionCoverage"] = coverage["by_group"].get(f"{rate}/mixed/{score['searchCeiling']}/{name}", {})


def require_cloth_cohort(receipt):
    require(receipt["ownerOutfit"] == "two-support" and receipt["otherWearersOutfit"] == "layered",
            "wrong_fixture", "The cost campaign differs from the R39 cohort")


def cloth_proof_boundaries(result):
    notes = result["unavailablePhases"]
    required = {}
    if any("renderer" in note.casefold() for note in notes):
        required["renderer_submission"] = "unmeasured"
    if any("vendor" in note.casefold() for note in notes):
        required["vendor_cpu_attribution"] = "partial"
    if notes and not required:
        required["preparation_cpu_scope"] = "unverified"
    return {
        "cpu_scope": "caller_thread",
        "required_cpu_proof": required,
        "later_gpu_gate": {"t4_gpu_execution": "unmeasured"},
        "producer_notes": notes,
    }
