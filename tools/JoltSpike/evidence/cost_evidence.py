"""Verify the independent receipts for scoring and attribution in one cost job."""

import json
from subprocess import CalledProcessError
from zipfile import BadZipFile

from evidence_checks import EvidenceError, require
from receipt_io import NATIVE_FILES, RUNNER_FIELDS, sha256, verified_member, verify_executed_recipe


COST_PROOF_ERRORS = (KeyError, OSError, TypeError, ValueError, BadZipFile, CalledProcessError)


def cost_proof_error(error):
    return error if isinstance(error, EvidenceError) else EvidenceError("missing_proof", str(error))


def verify_cost(evidence, workload, rid, variant, recipe, observed=None):
    name = f"cost-{workload}-{rid}-{variant}"
    job = f"Test: {name}"
    samples = evidence.campaign["samples"]
    if observed is None:
        observed = {}
    failures = []

    def attempt(check, *args):
        try:
            return check(*args)
        except COST_PROOF_ERRORS as error:
            failures.append(cost_proof_error(error))

    def verify_manifest(artifact, archive):
        manifest = evidence.manifest(artifact, archive, "identity.json", f"cost-{workload}", job, rid)
        verify_executed_recipe(archive, manifest, "recipe", recipe, artifact)
        return manifest

    def read_pass(artifact, archive, manifest, mode):
        reason = "missing_attribution" if mode == "attribution" else "missing_tests"
        require(f"{mode}.json" in archive.namelist(), reason, f"{name}: the {mode} receipt is absent")
        if workload == "cloth":
            verified_member(archive, manifest, f"{mode}-fallback-host.dll")
        audit_bytes = verified_member(archive, manifest, f"{mode}-audit.json")
        audit = json.loads(audit_bytes)
        binary = verified_member(archive, manifest, f"{mode}-{NATIVE_FILES[rid]}")
        database = verified_member(archive, manifest, f"{mode}-compile_commands.json")
        verified_member(archive, manifest, f"{mode}-managed.dll")
        verified_member(archive, manifest, f"{mode}-adapter.dll")
        verified_member(archive, manifest, f"{mode}-bepu.dll")
        verified_member(archive, manifest, f"{mode}-runtime.txt")
        receipt = json.loads(verified_member(archive, manifest, f"{mode}.json"))
        request = receipt["approval"]["request"]
        probes = mode == "attribution"
        flags = (int(variant == "on") | 2 | (8 if rid == "osx-arm64" else 4)
                 | 16 | (32 if mode == "attribution" else 0))
        require(receipt["binaryFlags"] == flags and audit["floatingPoint"] == "precise/no-contraction"
                and audit["instructionSet"] == ("NEON" if rid == "osx-arm64" else "SSE2")
                and receipt["host"]["rid"] == rid
                and audit["sha"] == manifest["source"] == request["sha"] and audit["rid"] == rid == request["rid"]
                and audit["compileCommandsHash"] == sha256(database)
                and audit["artifactHash"] == sha256(binary) == request["artifactHash"]
                and audit["runner"] == request["runner"]
                and audit["runner"]["run"] == str(manifest["run"])
                and audit["runner"]["attempt"] == str(manifest["attempt"])
                and audit["runner"]["name"] == manifest["runner"] and audit["runner"]["job"] == manifest["job"]
                and audit["determinism"] == variant == request["determinism"]
                and audit["instrumented"] == receipt["managedProbes"] == (mode == "attribution")
                and receipt["approval"]["build"] == audit and request["auditHash"] == sha256(audit_bytes)
                and receipt["host"]["configuration"] == "Release" and receipt["mode"] == "measure"
                and request["fixtureHash"] == recipe and request["pass"] == mode
                and request["workload"] == workload and request["count"] == str(samples)
                and receipt["approval"]["samples"] == samples
                and (workload != "cloth" or (receipt["result"]["pass"] == mode
                     and receipt["result"]["fallbackHostProbes"] == (mode == "attribution")
                     and receipt["result"].get("clothProbes") == {"adapter": probes, "costTool": probes})),
                "wrong_build", f"{name}: {mode} does not match its audited build or approved recipe")
        observed[mode] = receipt
        evidence.proof[artifact].setdefault("observed", {})[mode] = {**receipt, "result": {
            key: {"count": len(value)} if key in ("scoringSamples", "attributionSamples", "samples") else value
            for key, value in receipt["result"].items()
        }}

    def read_archive(artifact, modes):
        with evidence.open(artifact) as archive:
            manifest = verify_manifest(artifact, archive)
            for mode in modes:
                attempt(read_pass, artifact, archive, manifest, mode)
            if workload == "physics" and artifact == name and len(observed) == 2:
                verify_combined(archive, manifest)
            return manifest

    def verify_combined(archive, manifest):
        combined = json.loads(verified_member(archive, manifest, "combined.json"))
        require(all(combined[key] == value for key, value in observed.items())
                and combined["scoreEligible"] == (variant == "on"),
                "wrong_build", f"{name}: the combined receipt does not match both passes")

    def read_attribution(modes):
        require(evidence.artifact_name(name) in evidence.artifacts, "missing_attribution",
                f"{name}: the attribution artifact is absent")
        return read_archive(name, modes)

    scoring_name = f"{name}-scoring"
    split = workload == "cloth" or evidence.artifact_name(scoring_name) in evidence.artifacts
    scoring = attempt(read_archive, scoring_name, ("scoring",)) if split else None
    attribution = attempt(read_attribution, ("attribution",) if split else ("scoring", "attribution"))
    if failures:
        raise failures[0]
    if split:
        require(all(scoring[key] == attribution[key] for key in RUNNER_FIELDS),
                "wrong_build", f"{name}: the passes report different runner images")
    evidence.success(job)
    return observed
