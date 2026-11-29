#!/usr/bin/env python3
"""Collect the evidence for the six Jolt adoption bars from exact-head Actions runs."""

import argparse
from collections import defaultdict
from datetime import datetime
import io
import json
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree
from zipfile import BadZipFile, ZipFile

from receipt_io import FIXTURES, NATIVE_FILES, package_hashes, sha256, source_digest


class EvidenceError(ValueError):
    def __init__(self, reason, detail):
        super().__init__(detail)
        self.reason = reason


def require(condition, reason, detail):
    if not condition:
        raise EvidenceError(reason, detail)


def packaged_sources(run, head, packages):
    require(run["head_sha"] == head and all(row["source"] == head for row in packages),
            "foreign_head", "The run or packaged evidence has a different source")
    rids = tuple(row["rid"] for row in packages)
    require(len(rids) == len(NATIVE_FILES) and set(rids) == NATIVE_FILES.keys(),
            "missing_rid", "Packaged evidence must cover each of the four RIDs once")
    return rids


def union_seconds(intervals):
    total = 0
    end = float("-inf")
    for start, stop in sorted(intervals):
        total += max(0, stop - max(start, end))
        end = max(end, stop)
    return total


def within_run_attribution(timeline):
    spike = [job for job in timeline if job["spike"]]
    baseline = [job for job in timeline if not job["spike"]]
    require(baseline and spike, "missing_timeline", "PR attribution requires spike and baseline jobs")
    start = min(job["start"] for job in timeline)
    end = max(job["end"] for job in timeline)
    without = max(job["end"] for job in baseline) - min(job["start"] for job in baseline)
    critical = [job for job in baseline if job["end"] == max(row["end"] for row in baseline)]
    require(all(job.get("pool") and job.get("created") is not None for job in critical)
            and all(job.get("pool") for job in spike),
            "missing_pool", "The runner pool or queue interval is unknown")
    shared = [(max(job["created"], other.get("hold_start", other["start"])),
               min(job.get("hold_start", job["start"]), other.get("hold_end", other["end"])))
              for job in critical for other in spike if job["pool"] == other["pool"]]
    contention = union_seconds((low, high) for low, high in shared if high > low)
    direct = end - start - without
    return {
        "raw_wall_seconds": end - start,
        "baseline_window_seconds": without,
        "direct_extension_seconds": direct,
        "contention_upper_bound_seconds": contention,
        "attributed_upper_bound_seconds": direct + contention,
        "spike_runner_minutes": sum(job.get("hold_end", job["end"]) -
                                    job.get("hold_start", job["start"]) for job in spike) / 60,
        "critical_job_ids": [job["id"] for job in critical],
        "jobs": timeline,
    }


def gh(*args):
    return subprocess.check_output(["gh", "api", *args])


class Actions:
    def __init__(self, repo, head):
        self.repo = repo
        self.head = head
        self.prefix = f"repos/{repo}"
        self.input_sha256 = source_digest(head)

    def get(self, path):
        return json.loads(gh(f"{self.prefix}/{path}"))

    def pages(self, path, key):
        pages = json.loads(gh("--paginate", "--slurp", f"{self.prefix}/{path}"))
        return [item for page in pages for item in page[key]]

    def jobs(self, run):
        return self.pages(f"actions/runs/{run['id']}/attempts/{run['run_attempt']}/jobs?per_page=100", "jobs")

    def workflow(self, identifier, event):
        run = self.get(f"actions/runs/{identifier}")
        require(run["head_sha"] == self.head, "foreign_head", f"Run {identifier} has a different head")
        require(run["event"] == event and run["path"].split("@")[0] == ".github/workflows/m3-jolt-spike.yml",
                "wrong_workflow", f"Run {identifier} is not the selected spike event")
        require(run["status"] == "completed", "incomplete_run", f"Run {identifier} is still in progress")
        return run

    def artifacts(self, run, jobs):
        artifacts = self.pages(f"actions/runs/{run['id']}/artifacts?per_page=100", "artifacts")
        return RunArtifacts(self, run, jobs, artifacts)

    def attribution(self, spike_run):
        runs = self.pages(f"actions/runs?head_sha={self.head}&event=pull_request&per_page=100", "workflow_runs")
        runs = [run for run in runs if run["head_sha"] == self.head and run["event"] == "pull_request"
                and run["head_branch"] == spike_run["head_branch"]
                and run["head_repository"]["id"] == spike_run["head_repository"]["id"]]
        suites = set()
        timeline = []
        for run in runs:
            require(run["status"] == "completed", "incomplete_run", f"PR run {run['id']} is still in progress")
            suite = self.get(f"check-suites/{run['check_suite_id']}")
            suites.add(suite["head_sha"])
            checks = self.pages(f"check-suites/{run['check_suite_id']}/check-runs?filter=all&per_page=100", "check_runs")
            by_id = {check["id"]: check for check in checks if check["app"]["slug"] == "github-actions"}
            for job in self.jobs(run):
                if job["conclusion"] == "skipped" or not job["runner_name"]:
                    continue
                check_id = int(job["check_run_url"].rsplit("/", 1)[-1])
                check = by_id.get(check_id)
                require(check and check["status"] == "completed" and check["head_sha"] == suite["head_sha"],
                        "missing_timeline", f"Missing completed check for job {job['id']}")
                created, start, end = map(seconds, (job.get("created_at"), check["started_at"], check["completed_at"]))
                hold_start, hold_end = map(seconds, (job["started_at"], job["completed_at"]))
                require(start is not None and end is not None and start <= end
                        and hold_start is not None and hold_end is not None and hold_start <= hold_end
                        and (created is None or created <= hold_start),
                        "missing_timeline", f"Invalid job times for {job['id']}")
                timeline.append({
                    "id": job["id"], "name": job["name"], "run": run["id"], "attempt": run["run_attempt"],
                    "spike": run["id"] == spike_run["id"], "pool": runner_pool(job["labels"]),
                    "labels": job["labels"], "created": created, "start": start, "end": end,
                    "hold_start": hold_start, "hold_end": hold_end,
                    "queue_seconds": hold_start - created if created is not None else None,
                })
        result = within_run_attribution(timeline)
        result["check_suite_heads"] = sorted(suites)
        return result


def seconds(value):
    return datetime.fromisoformat(value.replace("Z", "+00:00")).timestamp() if value else None


def runner_pool(labels):
    if len(labels) != 1:
        return None
    label = labels[0].lower()
    if re.fullmatch(r"macos-(latest|15|26)(-intel)?", label):
        return "macos-x64" if label.endswith("-intel") else "macos-arm64"
    if re.fullmatch(r"ubuntu-(latest|22\.04|24\.04|26\.04)(-arm)?", label):
        return "linux-arm64" if label.endswith("-arm") else "linux-x64"
    if re.fullmatch(r"windows-(latest|2022|2025|2025-vs2026)", label):
        return "win-x64"
    return None


class RunArtifacts:
    def __init__(self, api, run, jobs, artifacts):
        self.api = api
        self.run = run
        self.jobs = {job["name"]: job for job in jobs}
        self.artifacts = defaultdict(list)
        for artifact in artifacts:
            self.artifacts[artifact["name"]].append(artifact)
        self.proof = {}
        self.package = None

    def open(self, name):
        artifacts = self.artifacts[f"m3-jolt-{name}-{self.api.head}"]
        require(len(artifacts) == 1, "missing_artifact", f"Expected one {name} artifact")
        artifact, = artifacts
        require(not artifact["expired"] and artifact["workflow_run"]["id"] == self.run["id"]
                and artifact["workflow_run"]["head_sha"] == self.api.head,
                "foreign_artifact", f"Artifact {artifact['id']} has expired or belongs to a different run")
        archive = gh(f"{self.api.prefix}/actions/artifacts/{artifact['id']}/zip")
        digest = sha256(archive)
        require(artifact["digest"] == f"sha256:{digest}", "bad_digest", f"Artifact {artifact['id']} SHA-256 differs")
        self.proof[name] = {
            "artifact_id": artifact["id"], "sha256": digest, "bytes": artifact["size_in_bytes"],
            "run": self.run["id"], "attempt": self.run["run_attempt"],
        }
        return ZipFile(io.BytesIO(archive))

    def manifest(self, name, archive, path, kind, job_name, rid=None):
        manifest = json.loads(archive.read(path))
        require(manifest["source"] == self.api.head, "foreign_head", f"{name} has a different source")
        job = self.jobs.get(job_name)
        require(job and manifest["runner"] == job["runner_name"] and manifest["run"] == self.run["id"]
                and manifest["attempt"] == self.run["run_attempt"] and manifest["kind"] == kind
                and manifest["configuration"] == "Release" and manifest["rid"] == rid,
                "wrong_build", f"{name} is missing a matching Release job or run attempt")
        if rid:
            require(manifest["arch"].lower() == rid.split("-")[1], "wrong_build", f"{name} architecture differs")
        require(re.fullmatch("[0-9a-f]{40}", manifest["event_sha"])
                and (self.run["event"] == "pull_request" or manifest["event_sha"] == self.api.head),
                "foreign_head", f"{name} has a different event source")
        require(manifest["input_sha256"] == self.api.input_sha256, "wrong_fixture", f"{name} input digest differs")
        self.proof[name].update(job_id=job["id"], job=job_name)
        self.proof[name].setdefault("manifests", {})[path] = manifest
        return manifest

    def has_job(self, name):
        return self.jobs.get(name, {}).get("conclusion") not in (None, "skipped")

    def success(self, name):
        job = self.jobs.get(name)
        require(job and job["conclusion"] == "success", "job_failed", f"{name}: {job['conclusion'] if job else 'missing'}")


NATIVE_TESTS = {
    "abi.AbiHeaderIsC11", "khaoz_native_abi", "physics_world", "physics_shapes",
    "physics_dynamics", "physics_checkpoint", "wearable_cloth",
}
TRACE_TRIALS = ("single-1", "single-2", "single-restore", "bounded-1", "bounded-2", "bounded-restore")
COST_HOSTS = ("linux-x64", "osx-arm64")


def verified_member(archive, manifest, key, name=None):
    name = name or key
    data = archive.read(name)
    require(manifest["files"].get(key) == sha256(data), "bad_digest", f"{name} differs from the build receipt")
    return data


def counts(archive, path, required=(), minimum=1):
    root = ElementTree.fromstring(archive.read(path))
    if root.tag == "testsuite":
        results = [(test.attrib["name"], test.get("status") == "run" and
                    all(test.find(tag) is None for tag in ("error", "failure", "skipped")))
                   for test in root.findall("testcase")]
    else:
        results = []
        for test in root.findall(".//{*}UnitTestResult"):
            name = test.attrib["testName"]
            message = test.findtext("{*}Output/{*}ErrorInfo/{*}Message")
            results.append((f"{name}: {message}" if message else name, test.get("outcome") == "Passed"))
    require(len(results) >= minimum, "missing_tests", f"{path}: fewer than {minimum} results")
    missing = set(required) - {name for name, _ in results}
    require(not missing, "missing_tests", f"{path}: missing {', '.join(sorted(missing))}")
    first_failure = next((name for name, passed in results if not passed), None)
    require(not first_failure, "test_failed", f"{path}: {first_failure}")
    return len(results)


def validate_feed(evidence):
    if evidence.package:
        return evidence.package
    with evidence.open("feed") as archive:
        manifest = evidence.manifest("feed", archive, "identity.json", "feed", "Package: native")
        digest, name = archive.read("package.sha256").decode().split()
        package = archive.read(name)
        require(archive.read("head.txt").decode().strip() == evidence.api.head,
                "foreign_head", "Package source receipt differs")
        require(digest == sha256(package) == manifest["package_sha256"], "bad_digest", "Package SHA-256 differs")
        natives = package_hashes(io.BytesIO(package))
        require(natives == manifest["package_native_sha256"], "bad_digest", "Package runtime identities differ")
        evidence.proof["feed"]["package_bytes"] = len(package)
    evidence.success("Package: native")
    evidence.package = digest, natives
    return evidence.package


def link_package(manifest, package, rid):
    digest, natives = package
    require(manifest["package_sha256"] == digest and manifest["package_native_sha256"] == natives
            and manifest["files"].get("native") == natives[rid],
            "wrong_build", f"{rid}: the runtime asset differs from the verified package")


def verify_package_run(evidence, package, smoke):
    manifests = []
    for rid, library in NATIVE_FILES.items():
        with evidence.open(rid) as native, evidence.open(f"symbols-{rid}") as symbols:
            manifest = evidence.manifest(rid, native, "receipt/manifest.json", "native", f"Build: native-{rid}", rid)
            manifests.append(manifest)
            native_bytes = verified_member(native, manifest, "native", f"lib/{rid}/{library}")
            require(sha256(native_bytes) == package[1][rid], "wrong_build", f"{rid}: staged and packed libraries differ")
            for list_name, archive, prefix in (("library", native, ""), ("symbols", symbols, f"symbols/{rid}/")):
                listing = verified_member(native, manifest, f"{list_name}.sha256", f"receipt/{list_name}.sha256")
                rows = [line.split(maxsplit=1) for line in listing.decode().splitlines()]
                require(rows, "missing_artifact", f"{rid}: empty {list_name} hashes")
                for digest, path in rows:
                    require(path.startswith(prefix) and sha256(archive.read(path.removeprefix(prefix))) == digest,
                            "bad_digest", f"{rid}: {path} SHA-256 differs")
            evidence.proof[f"symbols-{rid}"].update({
                key: evidence.proof[rid][key] for key in ("job_id", "job", "manifests")
            })
            require(native.read("receipt/no-egress.txt").strip() and native.read("receipt/runtime.txt").strip(),
                    "missing_artifact", f"{rid}: missing offline or runtime proof")
            evidence.proof[rid].update({
                "native_bytes": len(native_bytes),
                "runtime_audit": native.read("receipt/runtime.txt").decode().strip(),
                "ctest_passed": counts(native, "receipt/ctest.xml", required=NATIVE_TESTS),
                "loader_passed": counts(native, "receipt/loader.trx", minimum=6),
            })
        evidence.success(f"Build: native-{rid}")
        if smoke:
            name = f"smoke-{rid}"
            with evidence.open(name) as archive:
                job = f"Test: native-smoke-{rid}"
                manifest = evidence.manifest(name, archive, "identity.json", "smoke", job, rid)
                link_package(manifest, package, rid)
                verified_member(archive, manifest, "managed", "NativeSmoke.dll")
                verified_member(archive, manifest, "adapter", "KhaozEngine.Physics.Jolt.dll")
                evidence.proof[name]["runtime"] = archive.read("runtime.txt").decode().strip()
            evidence.success(job)
    packaged_sources(evidence.run, evidence.api.head, manifests)


def verify_candidate(evidence, package, recipe):
    name = "candidate"
    job = "Test: packaged candidate fixtures"
    with evidence.open(name) as archive:
        manifest = evidence.manifest(name, archive, "trace/identity.json", "trace-smoke", job, "linux-x64")
        link_package(manifest, package, "linux-x64")
        require(manifest["files"]["recipe"] == recipe, "wrong_fixture", "The packaged trace recipe differs")
        verified_member(archive, manifest, "managed", "trace/JoltSpike.Trace.dll")
        verified_member(archive, manifest, "adapter", "trace/KhaozEngine.Physics.Jolt.dll")
        trace = json.loads(verified_member(archive, manifest, "single-1.json", "trace/single-1.json"))
        require(trace["Ticks"], "missing_tests", "The packaged trace smoke produced no ticks")
        observed = {}
        for suite in ("game", "movement", "tile"):
            manifest = evidence.manifest(name, archive, f"fixtures/{suite}-identity.json", "candidate", job, "linux-x64")
            link_package(manifest, package, "linux-x64")
            for suffix in (".dll", ".trx", "-adapter.dll"):
                verified_member(archive, manifest, f"{suite}{suffix}", f"fixtures/{suite}{suffix}")
            try:
                observed[suite] = counts(archive, f"fixtures/{suite}.trx")
            except EvidenceError as error:
                observed[suite] = str(error)
        evidence.proof[name]["fixture_results"] = observed
        failures = [result for result in observed.values() if isinstance(result, str)]
        require(not failures, "test_failed", failures[0] if failures else "")
    evidence.success(job)


def verify_guards(evidence):
    with evidence.open("lint") as archive:
        evidence.manifest("lint", archive, "identity.json", "lint", "Test: native-lint")
    evidence.success("Test: native-lint")
    with evidence.open("asan") as archive:
        manifest = evidence.manifest("asan", archive, "identity.json", "asan", "Test: native-asan", "linux-x64")
        verified_member(archive, manifest, "native", "libkhaoz_native.so")
        verified_member(archive, manifest, "managed", "KhaozEngine.Physics.Jolt.Tests.dll")
        evidence.proof["asan"].update({
            "ctest_passed": counts(archive, "ctest.xml", required=NATIVE_TESTS),
            "managed_passed": counts(archive, "asan.trx", minimum=6),
        })
    evidence.success("Test: native-asan")
    for rid in NATIVE_FILES:
        evidence.success(f"Build: native-{rid}")


def verify_cloth(evidence, package):
    failures = []
    for rid in NATIVE_FILES:
        name = f"cloth-qualification-{rid}"
        job = "Test: cloth-qualification" if rid == "linux-x64" else f"Test: {name}"
        try:
            with evidence.open(name) as archive:
                manifest = evidence.manifest(name, archive, "identity.json", "cloth", job, rid)
                link_package(manifest, package, rid)
                verified_member(archive, manifest, "managed", "KhaozEngine.Physics.Jolt.Tests.dll")
                for underlayer in ("flat", "raised"):
                    for submission in ("direct", "batch"):
                        path = f"cloth-{underlayer}-{submission}.json"
                        data = archive.read(path)
                        row = json.loads(data)
                        summary = {key: value for key, value in row.items() if key not in ("Captures", "GateWindows")}
                        summary["sha256"] = sha256(data)
                        evidence.proof[name].setdefault("qualification", {})[path] = summary
                evidence.proof[name]["passed"] = counts(archive, "cloth-qualification.trx", minimum=4)
            evidence.success(job)
        except (EvidenceError, KeyError) as error:
            failures.append(f"{rid}: {error}")
    require(not failures, "cloth_qualification", failures[0] if failures else "")


def approved_recipe(manifest, workload, recipe, rid):
    approval = manifest["approval"]
    require(approval["cost_ref"] == manifest["source"] and approval["cost_workload"] == workload
            and approval["cost_host"] == rid and approval["cost_fixture_sha256"] == recipe
            and manifest["files"]["recipe"] == recipe,
            "wrong_fixture", f"{workload}: the dispatch and executed recipe differ")
    return approval


def first_tick_difference(expected, actual):
    for index, (left, right) in enumerate(zip(expected, actual), 1):
        if left == right:
            continue
        for wanted, got in zip(left["Fields"], right["Fields"]):
            if wanted != got:
                return f"tick {index}, {wanted['Path']} expected {wanted['Bits']}, observed {got['Path']} {got['Bits']}"
        return f"tick {index}: scalar count, tick ID or canonical hash differs"
    if len(expected) != len(actual):
        return f"tick count differs: expected {len(expected)}, observed {len(actual)}"
    return None


def verify_traces(evidence, recipe):
    package = validate_feed(evidence)
    verify_package_run(evidence, package, smoke=False)
    reference = None
    for rid in NATIVE_FILES:
        name = f"trace-repeat-{rid}"
        job = f"Test: {name}"
        with evidence.open(name) as archive:
            manifest = evidence.manifest(name, archive, "identity.json", "trace-repeat", job, rid)
            link_package(manifest, package, rid)
            approval = approved_recipe(manifest, "trace", recipe, "all")
            require(approval["cost_samples"] == "3" and approval["cost_determinism"] == "on",
                    "wrong_fixture", "Expected three approved deterministic trials per worker mode")
            verified_member(archive, manifest, "managed", "JoltSpike.Trace.dll")
            verified_member(archive, manifest, "adapter", "KhaozEngine.Physics.Jolt.dll")
            for trial in TRACE_TRIALS:
                ticks = json.loads(verified_member(archive, manifest, f"{trial}.json"))["Ticks"]
                require(ticks, "missing_tests", f"{rid} {trial}: no ticks")
                if reference is None:
                    reference = ticks
                difference = first_tick_difference(reference, ticks)
                require(not difference, "trace_mismatch", f"{rid} {trial}: {difference}")
            evidence.proof[name]["ticks_per_trial"] = len(reference)
        evidence.success(job)


def verify_cost(evidence, workload, rid, variant, recipe):
    name = f"cost-{workload}-{rid}-{variant}"
    job = f"Test: {name}"
    with evidence.open(name) as archive:
        manifest = evidence.manifest(name, archive, "identity.json", f"cost-{workload}", job, rid)
        approval = approved_recipe(manifest, workload, recipe, rid)
        samples = int(approval["cost_samples"])
        require(1 <= samples <= 600 and approval["cost_determinism"] == variant,
                "wrong_fixture", f"{name}: approved count or determinism differs")
        if workload == "cloth":
            verified_member(archive, manifest, "fallback-host.dll")
        observed = {}
        for mode in ("scoring", "attribution") if workload == "physics" else ("attribution",):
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
            require(audit["sha"] == manifest["source"] == request["sha"] and audit["rid"] == rid == request["rid"]
                    and audit["compileCommandsHash"] == sha256(database)
                    and audit["artifactHash"] == sha256(binary) == request["artifactHash"]
                    and audit["runner"] == request["runner"]
                    and audit["runner"]["run"] == str(manifest["run"])
                    and audit["runner"]["attempt"] == str(manifest["attempt"])
                    and audit["runner"]["name"] == manifest["runner"]
                    and audit["determinism"] == variant == request["determinism"]
                    and audit["instrumented"] == receipt["managedProbes"] == (mode == "attribution")
                    and receipt["approval"]["build"] == audit and request["auditHash"] == sha256(audit_bytes)
                    and receipt["host"]["configuration"] == "Release" and receipt["mode"] == "measure"
                    and request["fixtureHash"] == recipe and request["pass"] == mode
                    and request["workload"] == workload and request["count"] == str(samples)
                    and receipt["approval"]["samples"] == samples,
                    "wrong_build", f"{name}: {mode} does not match its audited build or approved recipe")
            observed[mode] = receipt
        evidence.proof[name]["observed"] = {
            mode: {**receipt, "result": {
                key: {"count": len(value)} if key in ("scoringSamples", "attributionSamples", "samples") else value
                for key, value in receipt["result"].items()
            }} for mode, receipt in observed.items()
        }
        if workload == "physics":
            combined = json.loads(verified_member(archive, manifest, "combined.json"))
            require(all(combined[key] == value for key, value in observed.items())
                    and combined["scoreEligible"] == (variant == "on"),
                    "wrong_build", f"{name}: the combined receipt does not match both passes")
    evidence.success(job)
    return observed


def variant_costs(manual, workload, recipes):
    results = []
    missing = []
    variants = ("on", "off") if workload == "physics" else ("on",)
    for rid in COST_HOSTS:
        for variant in variants:
            name = f"Test: cost-{workload}-{rid}-{variant}"
            matching = [run for run in manual if run.has_job(name)]
            if not matching:
                missing.append(f"{workload} {rid} determinism {variant}")
            for run in matching:
                observed = verify_cost(run, workload, rid, variant, recipes[workload])
                results.append((rid, variant, observed))
    require(not missing, "missing_campaign", "Missing approved runs for " + ", ".join(missing))
    return results


def grade_physics(manual, recipes):
    results = variant_costs(manual, "physics", recipes)
    for rid, variant, observed in results:
        if variant != "on":
            continue
        scoring = observed["scoring"]["result"]
        pairs = {pair["identity"]["recipe"]: pair["ratios"] for pair in scoring["pairs"]}
        require(pairs.keys() == {"tile", "active-dynamics"}, "missing_tests", f"{rid}: missing a paired workload")
        for case, ratio in pairs.items():
            p50, p95 = ratio["p50Ratio"], ratio["p95Ratio"]
            require(0 <= p50 <= 1 and 0 <= p95 <= 1.10,
                    "cost_bar", f"{rid} {case}: median {p50:.3f}x and p95 {p95:.3f}x Bepu")


def grade_cloth(manual, recipes):
    results = variant_costs(manual, "cloth", recipes)
    for rid, _, observed in results:
        result = observed["attribution"]["result"]
        require(result["samples"], "missing_tests", f"{rid}: no approved cloth samples")
        require(result["wholeWindowAvailable"], "missing_cost_window", f"{rid}: " + " ".join(result["unavailablePhases"]))
    raise EvidenceError("cloth_blockers", "Known rebind, closing-contact velocity and backstop friction defects require a fix")


def collect(api, pr_id, manual_ids):
    def load(run_id, event):
        run = api.workflow(run_id, event)
        return api.artifacts(run, api.jobs(run))

    primary = load(pr_id, "pull_request")
    manual = [load(run_id, "workflow_dispatch") for run_id in manual_ids]
    recipes = {
        kind: sha256(gh("-H", "Accept: application/vnd.github.raw+json",
                        f"{api.prefix}/contents/{path}?ref={api.head}"))
        for kind, path in FIXTURES.items()
    }
    rows = []
    details = {}

    def bar(number, reproduce, *checks):
        record = {"bar": number, "status": "Pass", "reproduction": reproduce}
        failures = []
        for check in checks:
            try:
                check()
            except (KeyError, OSError, ValueError, BadZipFile, ElementTree.ParseError,
                    subprocess.CalledProcessError) as error:
                failures.append({"reason": getattr(error, "reason", "missing_proof"), "detail": str(error)})
        if failures:
            record.update(status="Hold", reason=failures[0]["reason"], failures=failures,
                          first_failure_or_missing_proof=failures[0]["detail"])
        rows.append(record)

    def packages():
        package = validate_feed(primary)
        verify_package_run(primary, package, smoke=True)

    def attribution():
        details["pr_attribution"] = result = api.attribution(primary.run)
        require(result["attributed_upper_bound_seconds"] < 300, "pr_cost_bar",
                f"Attributed PR wall time was {result['attributed_upper_bound_seconds']:.0f} seconds")

    def traces():
        repeats = [run for run in manual
                   if any(run.jobs.get(f"Test: trace-repeat-{rid}", {}).get("runner_name") for rid in NATIVE_FILES)]
        require(len(repeats) == 1, "missing_campaign", "Supply one approved four-RID trace repeat run")
        verify_traces(repeats[0], recipes["trace"])

    bar(1, "tools/JoltSpike/evidence/test-candidate.sh", lambda: verify_candidate(primary, validate_feed(primary), recipes["trace"]))
    bar(2, "Approved physics dispatches and tools/JoltSpike/evidence/run-cost.sh", lambda: grade_physics(manual, recipes))
    bar(3, "Approved trace dispatch and tools/JoltSpike/evidence/run-trace.sh", traces)
    bar(4, "Offline build, native package and clean RID smoke jobs in m3-jolt-spike.yml", packages, attribution)
    bar(5, "Native lint and native ASan/UBSan jobs in m3-jolt-spike.yml", lambda: verify_guards(primary))
    bar(6, "Strict cape qualification and approved cloth dispatches",
        lambda: verify_cloth(primary, validate_feed(primary)), lambda: grade_cloth(manual, recipes))

    runs = {}
    for run in [primary, *manual]:
        runs[str(run.run["id"])] = {
            "url": run.run["html_url"], "event": run.run["event"], "attempt": run.run["run_attempt"],
            "conclusion": run.run["conclusion"], "artifacts": run.proof,
        }
    pr_heads = set(details.get("pr_attribution", {}).get("check_suite_heads", []))
    pr_heads.update(manifest["event_sha"] for artifact in primary.proof.values()
                    for manifest in artifact.get("manifests", {}).values())
    return {
        "repository": api.repo, "push_sha": api.head, "input_sha256": api.input_sha256, "recipe_sha256": recipes,
        "pr_check_suite_heads": sorted(pr_heads),
        "bars": rows, "runs": runs, **details,
    }


def markdown(receipt):
    def cell(value):
        return str(value).replace("|", "\\|").replace("\n", " ")

    headings = ("Bar", "Pass or hold", "Source SHA and input digest",
                "Runner image/arch, run/job/attempt and artifact IDs and SHA-256",
                "Reproduction", "First failure or missing proof")
    rows = ["| " + " | ".join(headings) + " |", "| " + " | ".join("---" for _ in headings) + " |"]
    source = f"{receipt['push_sha']} / {receipt['input_sha256']}"
    for bar in receipt["bars"]:
        number = bar["bar"]
        evidence = []
        for run in receipt["runs"].values():
            for name, artifact in run["artifacts"].items():
                if not belongs_to_bar(number, name):
                    continue
                manifest = next(iter(artifact.get("manifests", {}).values()), {})
                image = "/".join(manifest.get(key, "?") for key in ("image", "image_version", "arch"))
                evidence.append(f"{image}, {artifact['run']}/{artifact.get('job_id', '?')}/{artifact['attempt']}, "
                                f"{artifact['artifact_id']} {artifact['sha256']}")
        row = (number, bar["status"], source, "<br>".join(evidence) or "Missing",
               bar["reproduction"], bar.get("first_failure_or_missing_proof", ""))
        rows.append("| " + " | ".join(map(cell, row)) + " |")
    suite_heads = receipt["pr_check_suite_heads"]
    merge = sorted(set(suite_heads) - {receipt["push_sha"]})
    return ("# M3 Jolt spike evidence\n\n"
            f"Source SHA `{receipt['push_sha']}`\n\n"
            f"Separate PR check-suite SHA(s) {', '.join(merge) if merge else 'none recorded'}\n\n"
            + "\n".join(rows) + "\n\n## Machine-readable receipt\n\n"
            + "```json\n" + json.dumps(receipt, indent=2) + "\n```\n")


def belongs_to_bar(bar, artifact):
    if bar == 1:
        return artifact in ("candidate", "feed")
    if bar == 2:
        return artifact.startswith("cost-physics-")
    if bar == 3:
        return artifact == "feed" or artifact.startswith("trace-repeat-")
    if bar == 4:
        return artifact in (*NATIVE_FILES, "feed") or artifact.startswith(("symbols-", "smoke-"))
    if bar == 5:
        return artifact in ("lint", "asan") or artifact in NATIVE_FILES
    return artifact.startswith(("cloth-qualification-", "cost-cloth-"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", required=True)
    parser.add_argument("--head", required=True)
    parser.add_argument("--run", required=True, type=int, help="The ordinary spike PR run")
    parser.add_argument("--manual-run", action="append", default=[], type=int, help="Approved run, repeatable")
    parser.add_argument("--output", required=True, type=Path, help="Receipt path (.md or .json)")
    args = parser.parse_args()
    if not re.fullmatch("[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", args.repo):
        parser.error("--repo must be OWNER/REPO")
    if not re.fullmatch("[0-9a-f]{40}", args.head):
        parser.error("--head must be a full lower-case Git SHA")
    if len(set(args.manual_run)) != len(args.manual_run):
        parser.error("A manual run can only be supplied once")

    try:
        receipt = collect(Actions(args.repo, args.head), args.run, args.manual_run)
        output = markdown(receipt) if args.output.suffix == ".md" else json.dumps(receipt, indent=2) + "\n"
        args.output.write_text(output, encoding="utf-8")
    except (KeyError, OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"{error}\n")
    return int(any(row["status"] == "Hold" for row in receipt["bars"]))


if __name__ == "__main__":
    raise SystemExit(main())
