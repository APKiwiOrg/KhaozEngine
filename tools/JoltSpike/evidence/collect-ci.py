#!/usr/bin/env python3
"""Collect the evidence for the six Jolt adoption bars from exact-head Actions runs."""

import argparse
from collections import defaultdict
from fnmatch import fnmatchcase
import io
import json
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree
from zipfile import BadZipFile, ZipFile

from receipt_io import FIXTURES, NATIVE_FILES, package_hashes, recipe_blob, sha256, source_digest


from campaign import parse_ref
from candidate_inventory import SUITES, trx_rows, verify_inventory
from evidence_checks import (
    EvidenceError, approval_entries, approved_runs, cloth_controls, cloth_score, physics_attribution,
    physics_schedule, reference_endpoint_refusal, require, timing, trace_recipe_ticks, verify_trace,
)
from pr_attribution import (
    CAMPAIGN_PATH, WORKFLOW_PATH, attribution, pr_entry, require_complete_jobs, select_pr_runs,
    within_run_attribution, workflow_path,
)

RUNNER_FIELDS = ("image", "image_version", "arch")


def packaged_sources(run, head, packages):
    require(run["head_sha"] == head and all(row["source"] == head for row in packages),
            "foreign_head", "The run or packaged evidence has a different source")
    rids = tuple(row["rid"] for row in packages)
    require(len(rids) == len(NATIVE_FILES) and set(rids) == NATIVE_FILES.keys(),
            "missing_rid", "Packaged evidence must cover each of the four RIDs once")
    return rids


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
        require(run["event"] == event and workflow_path(run) == (CAMPAIGN_PATH if event == "push" else WORKFLOW_PATH),
                "wrong_workflow", f"Run {identifier} is not the selected spike event")
        require(run["status"] == "completed", "incomplete_run", f"Run {identifier} is still in progress")
        return run

    def artifacts(self, run, jobs):
        artifacts = self.pages(f"actions/runs/{run['id']}/artifacts?per_page=100", "artifacts")
        return RunArtifacts(self, run, jobs, artifacts)

    def pr_number(self, run):
        matches = [pr["number"] for pr in run["pull_requests"] if pr["head"]["sha"] == self.head]
        require(len(matches) == 1, "foreign_head", "The run lacks a unique PR at the requested head")
        return matches[0]

    def event_sha(self, run, number):
        selected = pr_entry(run, number)
        suite = self.get(f"check-suites/{run['check_suite_id']}")
        tested = pr_entry(suite, number)
        require(selected and tested and tested["head"]["sha"] == selected["head"]["sha"]
                and tested["base"]["ref"] == selected["base"]["ref"], "foreign_head",
                "The check suite belongs to a different PR source or base")
        return suite["head_sha"]

    def validate_pr_event(self, run, manifest):
        number = self.pr_number(run)
        expected = self.event_sha(run, number)
        actual = manifest["event_sha"]
        require(manifest.get("pr_number") == number and actual != self.head and
                (expected == self.head or expected == actual),
                "foreign_head", "The receipt names a different PR or merge revision")
        parents = [parent["sha"] for parent in self.get(f"git/commits/{actual}")["parents"]]
        require(len(parents) == 2 and parents[1] == self.head and
                parents[0] == manifest.get("pr_base_sha", parents[0]) and
                pr_entry(run, number)["base"]["ref"] == "main",
                "foreign_head", "The receipt's PR merge parents differ from the recorded event")
        require(self.get(f"compare/{parents[0]}...main?per_page=1")["status"] in ("ahead", "identical"),
                "foreign_head", "The recorded PR event base is outside current main history")

    def attribution(self, spike_run, smoke_jobs):
        return attribution(self, spike_run, smoke_jobs)


class RunArtifacts:
    def __init__(self, api, run, jobs, artifacts):
        self.api = api
        self.run = run
        self.jobs = {job["name"]: job for job in jobs}
        require(len(self.jobs) == len(jobs), "incomplete_run", "Selected attempt repeats a job display name")
        self.artifacts = defaultdict(list)
        for artifact in artifacts:
            self.artifacts[artifact["name"]].append(artifact)
        self.proof = {}
        self.package = None
        self.pr_event = None
        self.campaign = parse_ref("refs/heads/" + run["head_branch"]) if run["event"] == "push" else None

    def open(self, name):
        artifacts = self.artifacts[f"m3-jolt-{name}-{self.api.head}-a{self.run['run_attempt']}"]
        require(len(artifacts) == 1, "missing_artifact", f"Expected one {name} artifact")
        artifact, = artifacts
        require(not artifact["expired"] and artifact["workflow_run"]["id"] == self.run["id"]
                and artifact["workflow_run"]["head_sha"] == self.api.head,
                "foreign_artifact", f"Artifact {artifact['id']} has expired or belongs to a different run")
        archive = gh(f"{self.api.prefix}/actions/artifacts/{artifact['id']}/zip")
        digest = sha256(archive)
        require(artifact["digest"] == f"sha256:{digest}", "bad_digest", f"Artifact {artifact['id']} SHA-256 differs")
        self.proof.setdefault(name, {}).update(
            artifact_id=artifact["id"], sha256=digest, bytes=artifact["size_in_bytes"],
            run=self.run["id"], attempt=self.run["run_attempt"],
        )
        return ZipFile(io.BytesIO(archive))

    def manifest(self, name, archive, path, kind, job_name, rid=None):
        manifest = json.loads(archive.read(path))
        require(manifest["source"] == self.api.head, "foreign_head", f"{name} has a different source")
        job_name = self.display_name(job_name)
        job = self.jobs.get(job_name)
        producer = {
            "native": "native-build", "feed": "native-pack", "smoke": "native-smoke",
            "lint": "native-lint", "asan": "native-asan", "candidate": "candidate-fixtures",
            "trace-smoke": "candidate-fixtures", "trace-repeat": "trace-repeat",
            "cloth": "native-smoke" if rid == "osx-arm64" else "cloth-qualification",
            "cost-physics": "cost", "cost-cloth": "cost",
        }[kind]
        require(job and manifest.get("job") == producer and job["run_id"] == self.run["id"]
                and job.get("run_attempt", self.run["run_attempt"]) == self.run["run_attempt"]
                and job["head_sha"] in (self.api.head, manifest["event_sha"]) and manifest["runner"] == job["runner_name"] and manifest["run"] == self.run["id"]
                and manifest["attempt"] == self.run["run_attempt"] and manifest["kind"] == kind
                and manifest["configuration"] == "Release" and manifest["rid"] == rid,
                "wrong_build", f"{name} is missing a matching Release job or run attempt")
        if rid:
            require(manifest["arch"].lower() == rid.split("-")[1], "wrong_build", f"{name} architecture differs")
        runner = {key: manifest.get(key) for key in RUNNER_FIELDS}
        proof = self.proof[name]
        require(all(isinstance(value, str) and value for value in runner.values())
                and proof.setdefault("runner", runner) == runner,
                "wrong_build", f"{name} lacks a consistent producer runner image, version or architecture")
        proof.update(job_id=job["id"], job=job_name)
        require(re.fullmatch("[0-9a-f]{40}", manifest["event_sha"]), "foreign_head", f"{name} has no event SHA")
        if self.campaign is None:
            identity = manifest.get("pr_number"), manifest["event_sha"], manifest.get("pr_base_sha")
            if self.pr_event is None:
                self.api.validate_pr_event(self.run, manifest)
                self.pr_event = identity
            require(self.pr_event == identity, "foreign_head", f"{name} names a different PR event")
        else:
            expected = {**self.campaign, "sha": self.api.head, "ref": "refs/heads/" + self.run["head_branch"],
                        "run": self.run["id"], "attempt": self.run["run_attempt"], "recipe_sha256": self.recipe}
            require(manifest["event_sha"] == self.api.head and manifest.get("campaign") == expected,
                    "wrong_fixture", f"{name} differs from the approved campaign checkout, recipe or attempt")
        require(manifest["input_sha256"] == self.api.input_sha256, "wrong_fixture", f"{name} input digest differs")
        proof.setdefault("manifests", {})[path] = manifest
        return manifest

    def require_attempt(self):
        package = {f"Build: native-{rid}" for rid in NATIVE_FILES} | {"Package: native"}
        inactive = set()
        if self.campaign is None:
            names = {self.display_name(name) for name in package} | {
                *(f"Test: native-smoke-{rid}" for rid in NATIVE_FILES),
                "Test: cloth-qualification", "Test: cloth-qualification-linux-arm64",
                "Test: cloth-qualification-win-x64", "Test: native-lint",
                "Test: native-asan", "Test: packaged candidate fixtures",
            }
        elif self.campaign["workload"] == "trace":
            names = {self.display_name(name) for name in package} | {
                *(f"Test: trace-repeat-{rid}" for rid in NATIVE_FILES), "Scope",
            }
            inactive = {
                "Test: cost-${{ needs.campaign-inputs.outputs.workload }}-"
                "${{ needs.campaign-inputs.outputs.host }}-${{ needs.campaign-inputs.outputs.determinism }}",
                "Test: cost-trace-all-on",
            }
        else:
            campaign = self.campaign
            names = {"Scope", f"Test: cost-{campaign['workload']}-{campaign['host']}-{campaign['determinism']}"}
            inactive = {"Package", "Test: trace-repeat-${{ matrix.rid }}"}
        extras = self.jobs.keys() - names
        require(names <= self.jobs.keys() and extras <= inactive and all(
            job["run_id"] == self.run["id"] and job.get("run_attempt", self.run["run_attempt"]) == self.run["run_attempt"]
            and job["conclusion"] is not None for job in self.jobs.values()
        ), "incomplete_run", f"Run {self.run['id']} does not have the complete selected attempt")
        if self.campaign is not None:
            require(all(self.jobs[name]["conclusion"] != "skipped" for name in names),
                    "incomplete_run", f"Run {self.run['id']} skipped an active campaign job")
            require(all(self.jobs[name]["conclusion"] == "skipped" for name in extras),
                    "incomplete_run", f"Run {self.run['id']} executed an inactive campaign job")
            require(self.campaign["workload"] != "trace" or len(extras) <= 1,
                    "incomplete_run", f"Run {self.run['id']} repeats the inactive cost job")
            self.success("Scope")

    def display_name(self, name):
        if name == "Package: native" or name.startswith("Build: native-"):
            return "Package / " + name
        return name

    def success(self, name):
        job = self.jobs.get(self.display_name(name))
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
    require(path in archive.namelist(), "missing_tests", f"{path}: required result member is absent")
    root = ElementTree.fromstring(archive.read(path))
    if root.tag == "testsuite":
        results = [(test.attrib["name"], test.get("status") == "run" and
                    all(test.find(tag) is None for tag in ("error", "failure", "skipped")), "")
                   for test in root.findall("testcase")]
    else:
        results = list(trx_rows(root))

    first_failure = next((f"{name}: {detail}" for name, passed, detail in results if not passed), None)
    require(not first_failure, "test_failed", f"{path}: {first_failure}")
    require(len(results) >= minimum, "missing_tests", f"{path}: fewer than {minimum} results")
    missing = {pattern for pattern in required if not any(fnmatchcase(name, pattern) for name, _, _ in results)}
    require(not missing, "missing_tests", f"{path}: missing {', '.join(sorted(missing))}")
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
                key: evidence.proof[rid][key] for key in ("job_id", "job", "runner", "manifests")
            })
            require(native.read("receipt/no-egress.txt").strip() and native.read("receipt/runtime.txt").strip(),
                    "missing_artifact", f"{rid}: missing offline or runtime proof")
            evidence.proof[rid].update({
                "native_bytes": len(native_bytes),
                "runtime_audit": native.read("receipt/runtime.txt").decode().strip(),
                "ctest_passed": counts(native, "receipt/ctest.xml", required=NATIVE_TESTS),
                "loader_passed": counts(native, "receipt/loader.trx", ("*.NativeLoaderTests.*",), minimum=6),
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
                result = json.loads(verified_member(archive, manifest, "result.json"))
                require(result["exit"] == 0, "job_failed", f"{rid}: package smoke step failed")
                evidence.proof[name]["smoke_step_exit"] = result["exit"]
    packaged_sources(evidence.run, evidence.api.head, manifests)


def verify_candidate(evidence, package, recipe, expected_ticks):
    name = "candidate"
    job = "Test: packaged candidate fixtures"
    with evidence.open(name) as archive:
        observed, managed_receipts = {}, []
        evidence.proof[name]["managed_movement_receipts"] = managed_receipts
        for suite in SUITES:
            path = f"fixtures/{suite}.trx"
            try:
                manifest = evidence.manifest(name, archive, f"fixtures/{suite}-identity.json", "candidate", job, "linux-x64")
                link_package(manifest, package, "linux-x64")
                for suffix in (".dll", ".trx", "-adapter.dll"):
                    verified_member(archive, manifest, f"{suite}{suffix}", f"fixtures/{suite}{suffix}")
                if suite != "installed-shapes":
                    verified_member(archive, manifest, f"{suite}-bepu.dll", f"fixtures/{suite}-bepu.dll")
                    managed_receipts.append(path)
                observed[suite] = verify_inventory(suite, archive.read(path))
            except (EvidenceError, KeyError, ElementTree.ParseError) as error:
                observed[suite] = str(error)
        evidence.proof[name]["fixture_results"] = observed
        manifest = evidence.manifest(name, archive, "trace/identity.json", "trace-smoke", job, "linux-x64")
        link_package(manifest, package, "linux-x64")
        verify_executed_recipe(archive, manifest, "trace/recipe", recipe, "packaged trace")
        verified_member(archive, manifest, "managed", "trace/JoltSpike.Trace.dll")
        verified_member(archive, manifest, "adapter", "trace/KhaozEngine.Physics.Jolt.dll")
        trace = json.loads(verified_member(archive, manifest, "single-1.json", "trace/single-1.json"))
        verify_trace(trace, expected_ticks, 32)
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
            "managed_passed": counts(archive, "asan.trx", (
                "*.PhysicsLeaseTests.DisposalWaitsForAdmittedReaderAndReaderCannotWrite",
                "*.PhysicsBatchTests.RejectedStaticCapacityLeavesTheWorldUsable",
            ), minimum=6),
            "guard_evidence_paths": {
                "stale_handles": "ctest.xml: physics_world/InvalidTokenRefusesOnlyItsBrokenRule (stale subcase)",
                "read_leases": "asan.trx: PhysicsLeaseTests.DisposalWaitsForAdmittedReaderAndReaderCannotWrite",
                "capacity_and_partial_publication": "ctest.xml: physics_world/CapacityFaultDoesNotPublishTick, "
                                                   "wearable_cloth. "
                                                   "asan.trx: PhysicsBatchTests.RejectedStaticCapacityLeavesTheWorldUsable",
            },
        })
    evidence.success("Test: native-asan")
    for rid in NATIVE_FILES:
        evidence.success(f"Build: native-{rid}")


def verify_cloth(evidence, package):
    failures = []
    for rid in NATIVE_FILES:
        name = f"cloth-qualification-{rid}"
        job = {"osx-arm64": "Test: native-smoke-osx-arm64", "linux-x64": "Test: cloth-qualification"}.get(
            rid, f"Test: {name}")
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
                evidence.proof[name]["passed"] = counts(archive, "cloth-qualification.trx",
                                                        ("*.DetailedCapeMeetsFrozenGates*",), minimum=4)
                require(json.loads(archive.read("result.json"))["exit"] == 0,
                        "cloth_qualification", f"{rid} independent cloth check failed")
            if rid != "osx-arm64":
                evidence.success(job)
        except (EvidenceError, KeyError) as error:
            failures.append(f"{rid}: {error}")
    require(not failures, "cloth_qualification", failures[0] if failures else "")


def verify_cloth_control(evidence):
    name = "linux-x64"
    with evidence.open(name) as archive:
        manifest = evidence.manifest(name, archive, "receipt/manifest.json", "native", f"Build: native-{name}", name)
        receipt = json.loads(verified_member(archive, manifest, "cloth-control.json", "receipt/cloth-control.json"))
        require(receipt["mode"] == "smoke" and receipt["workload"] == "cloth" and not receipt["result"]["samples"],
                "wrong_fixture", "The R38 and R39 controls need the real untimed cloth smoke")
        evidence.proof[name]["cloth_control"] = cloth_controls(receipt["result"])
    evidence.success(f"Build: native-{name}")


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


def verify_traces(evidence, recipe, expected_ticks, reference=None):
    package = validate_feed(evidence)
    verify_package_run(evidence, package, smoke=False)
    for rid in NATIVE_FILES:
        name = f"trace-repeat-{rid}"
        job = f"Test: {name}"
        with evidence.open(name) as archive:
            manifest = evidence.manifest(name, archive, "identity.json", "trace-repeat", job, rid)
            link_package(manifest, package, rid)
            verify_executed_recipe(archive, manifest, "recipe", recipe, "trace repeat")
            verified_member(archive, manifest, "managed", "JoltSpike.Trace.dll")
            verified_member(archive, manifest, "adapter", "KhaozEngine.Physics.Jolt.dll")
            for trial in TRACE_TRIALS:
                trace = json.loads(verified_member(archive, manifest, f"{trial}.json"))
                ticks = verify_trace(trace, expected_ticks, 32 if trial.endswith("-restore") else None)
                if reference is None:
                    reference = ticks
                difference = first_tick_difference(reference, ticks)
                require(not difference, "trace_mismatch", f"{rid} {trial}: {difference}")
            evidence.proof[name]["ticks_per_trial"] = len(reference)
        evidence.success(job)
    return reference


def verify_executed_recipe(archive, manifest, path, expect, name):
    require(path in archive.namelist() and manifest["files"]["recipe"] == expect
            and sha256(archive.read(path)) == expect,
            "wrong_fixture", f"{name}: executed recipe differs from the approved bytes")


def verify_cost(evidence, workload, rid, variant, recipe):
    name = f"cost-{workload}-{rid}-{variant}"
    job = f"Test: {name}"
    with evidence.open(name) as archive:
        manifest = evidence.manifest(name, archive, "identity.json", f"cost-{workload}", job, rid)
        samples = evidence.campaign["samples"]
        verify_executed_recipe(archive, manifest, "recipe", recipe, name)
        observed = {}
        for mode in ("scoring", "attribution"):
            if workload == "cloth":
                require(f"{mode}.json" in archive.namelist(), "missing_tests",
                        f"{name}: the {mode} receipt is absent")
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
                         and receipt["result"]["fallbackHostProbes"] == (mode == "attribution"))),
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


def variant_costs(campaigns, entries, workload, recipes):
    variants = ("on", "off") if workload == "physics" else ("on",)
    selected = approved_runs(workload, entries, campaigns)
    require({(run.campaign["host"], run.campaign["determinism"]) for run in selected} ==
            {(rid, variant) for rid in COST_HOSTS for variant in variants},
            "missing_campaign", f"{workload}: approval must cover both hosts and required determinism variants")
    for run in selected:
        rid, variant = run.campaign["host"], run.campaign["determinism"]
        yield run, verify_cost(run, workload, rid, variant, recipes[workload])


def grade_physics(campaigns, entries, recipes, warm, deltas):
    matched = defaultdict(dict)
    failures = []
    for run, observed in variant_costs(campaigns, entries, "physics", recipes):
        campaign = run.campaign
        rid, variant, window = campaign["host"], campaign["determinism"], campaign["window"]
        name = f"cost-physics-{rid}-{variant}"
        scoring = observed["scoring"]["result"]
        physics_schedule(scoring["scoringSamples"], campaign["samples"], warm)
        summary = physics_attribution(observed["attribution"]["result"], campaign["samples"], warm)
        run.proof[name]["attribution_summary"] = summary
        require(scoring["matched"] is True and observed["attribution"]["result"]["matched"] is True and
                scoring["observations"] == observed["attribution"]["result"]["observations"],
                "wrong_fixture", f"{rid} window {window}: scoring and attribution inputs differ")
        frequency = observed["scoring"]["clockFrequencyHz"]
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
            manifest = run.proof[name]["manifests"]["identity.json"]
            match_input = (observations[(case, "Jolt")], campaign["samples"], observed["scoring"]["host"],
                           manifest["image"], manifest["image_version"])
            pair = matched[(rid, campaign["samples"], window, case)]
            require(variant not in pair, "wrong_fixture", f"{rid} {case} window {window}: flag pair repeats")
            pair[variant] = candidate, match_input
            run.proof[name].setdefault("scoring_summary", {})[case] = {
                "nanoseconds": clocks, "medianRatio": p50, "p95Ratio": p95,
            }
            if variant == "on" and (p50 > 1 or p95 > 1.10):
                failures.append(f"{rid} {case} window {window}: median {p50:.3f}x and p95 {p95:.3f}x Bepu")
    for (rid, samples, window, case), variants in matched.items():
        require(variants.keys() == {"on", "off"} and variants["on"][1] == variants["off"][1],
                "wrong_fixture", f"{rid} {case} window {window}: flag comparison inputs or hosted images differ")
        deltas[f"{rid}/{case}/{samples}/w{window}"] = {field: variants["on"][0][field] - variants["off"][0][field]
                                            for field in ("median", "p95")}
    require(not failures, "cost_bar", failures[0] if failures else "")


def grade_cloth(campaigns, entries, recipes):
    failures = []
    for run, observed in variant_costs(campaigns, entries, "cloth", recipes):
        rid, variant = run.campaign["host"], run.campaign["determinism"]
        name = f"cost-cloth-{rid}-{variant}"
        result = observed["scoring"]["result"]
        attribution = observed["attribution"]["result"]
        for receipt in (result, attribution):
            require(receipt["ownerOutfit"] == "two-support" and receipt["otherWearersOutfit"] == "layered",
                    "wrong_fixture", "The cost campaign differs from the R39 cohort")
        run.proof[name]["reference_endpoint_refusals"] = [
            row for row in result["observations"] if reference_endpoint_refusal(row)
        ]
        run.proof[name]["attribution_refusals"] = [
            row for row in attribution["observations"] if row.get("attributionRefusal") is not None
        ]
        try:
            score = cloth_score(result, run.campaign["samples"])
            run.proof[name]["score"] = score
            ceiling = score["rungs"][str(score["searchCeiling"])]
            require(ceiling["status"] == "Pass", "cloth_budget", ceiling["firstFailure"])
            require(result["wholeWindowAvailable"] and not result["unavailablePhases"],
                    "missing_cost_window", " ".join(result["unavailablePhases"]) or "Full renderer preparation is absent")
        except EvidenceError as error:
            failures.append(error)
    if failures:
        raise failures[0]


def collect(api, pr_id, campaign_ids, approval=None):
    fixture_data = {kind: recipe_blob(api.head, path) for kind, path in FIXTURES.items()}
    recipes = {kind: sha256(data) for kind, data in fixture_data.items()}
    expected_ticks = trace_recipe_ticks(fixture_data["trace"])
    warm = json.loads(fixture_data["physics"])["warmTicks"]
    entries = approval_entries(approval, api.head, recipes) if approval is not None else []

    def load(run_id, event):
        run = api.workflow(run_id, event)
        evidence = api.artifacts(run, api.jobs(run))
        evidence.require_attempt()
        if evidence.campaign:
            evidence.recipe = recipes[evidence.campaign["workload"]]
        return evidence

    primary = load(pr_id, "pull_request")
    campaigns = [load(run_id, "push") for run_id in campaign_ids]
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
        mac_smoke = primary.proof.get("smoke-osx-arm64", {})
        smoke_jobs = {mac_smoke["job_id"]} if mac_smoke.get("smoke_step_exit") == 0 else set()
        details["pr_attribution"] = result = api.attribution(primary.run, smoke_jobs)
        require(result["attributed_upper_bound_seconds"] < 300, "pr_cost_bar",
                f"Attributed PR wall time was {result['attributed_upper_bound_seconds']:.0f} seconds")

    def traces():
        reference = None
        for run in approved_runs("trace", entries, campaigns):
            reference = verify_traces(run, recipes["trace"], expected_ticks, reference)

    def cloth_blockers():
        raise EvidenceError("cloth_blockers", "Closing-contact velocity and backstop friction defects still require a fix")

    def packaged_candidate():
        verify_candidate(primary, validate_feed(primary), recipes["trace"], expected_ticks)

    bar(1, "tools/JoltSpike/evidence/test-candidate.sh", packaged_candidate)
    bar(2, "Approved physics campaign refs and tools/JoltSpike/evidence/run-cost.sh",
        lambda: grade_physics(campaigns, entries, recipes, warm, details.setdefault("flag_on_minus_off_ns", {})))
    bar(3, "Approved trace campaign refs and tools/JoltSpike/evidence/run-trace.sh", traces)
    bar(4, "Offline build, native package and clean RID smoke jobs in m3-jolt-spike.yml", packages, attribution)
    bar(5, "Native lint and native ASan/UBSan jobs in m3-jolt-spike.yml", lambda: verify_guards(primary))
    bar(6, "Strict cape qualification and approved cloth campaign refs",
        lambda: verify_cloth(primary, validate_feed(primary)), lambda: verify_cloth_control(primary),
        lambda: grade_cloth(campaigns, entries, recipes), cloth_blockers)

    runs = {}
    for run in [primary, *campaigns]:
        runs[str(run.run["id"])] = {
            "url": run.run["html_url"], "event": run.run["event"], "attempt": run.run["run_attempt"],
            "conclusion": run.run["conclusion"], "artifacts": run.proof, "campaign": run.campaign,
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
                "Runner image/version/arch, run/job/attempt and artifact IDs and SHA-256",
                "Reproduction", "First failure or missing proof")
    rows = ["| " + " | ".join(headings) + " |", "| " + " | ".join("---" for _ in headings) + " |"]
    source = f"{receipt['push_sha']} / {receipt['input_sha256']}"
    for bar in receipt["bars"]:
        number = bar["bar"]
        evidence = []
        for run in receipt["runs"].values():
            for name, artifact in run["artifacts"].items():
                if "runner" not in artifact or not belongs_to_bar(number, name, run):
                    continue
                image = "/".join(artifact["runner"][key] for key in RUNNER_FIELDS)
                identifier = artifact["artifact_id"]
                url = f"https://github.com/{receipt['repository']}/actions/runs/{artifact['run']}/artifacts/{identifier}"
                item = (f"{image}, {artifact['run']}/{artifact.get('job_id', '?')}/{artifact['attempt']}, "
                        f"[artifact {identifier}]({url}) {artifact['sha256']}")
                if number == 3 and not run["campaign"] and name == "candidate":
                    item += " (managed movement TRX: " + ", ".join(artifact["managed_movement_receipts"]) + ")"
                evidence.append(item)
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


def belongs_to_bar(bar, artifact, run):
    campaign = (run["campaign"] or {}).get("workload")
    if campaign:
        return (bar == 2 and campaign == "physics" and artifact.startswith("cost-physics-")
                or bar == 6 and campaign == "cloth" and artifact.startswith("cost-cloth-")
                or bar == 3 and campaign == "trace" and
                (artifact in (*NATIVE_FILES, "feed") or artifact.startswith(("trace-repeat-", "symbols-"))))
    if bar == 1:
        return artifact in ("candidate", "feed")
    if bar == 3:
        return artifact == "candidate" and bool(run["artifacts"][artifact].get("managed_movement_receipts"))
    if bar == 4:
        return artifact in (*NATIVE_FILES, "feed") or artifact.startswith(("symbols-", "smoke-"))
    if bar == 5:
        return artifact in ("lint", "asan") or artifact in NATIVE_FILES
    return bar == 6 and (artifact == "linux-x64" or artifact.startswith("cloth-qualification-"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", required=True)
    parser.add_argument("--head", required=True)
    parser.add_argument("--run", required=True, type=int, help="The ordinary spike PR run")
    parser.add_argument("--campaign-run", "--manual-run", action="append", default=[], type=int,
                        help="Approved campaign push run, repeatable")
    parser.add_argument("--approval", type=Path, help="Controller manifest with the approved campaign windows")
    parser.add_argument("--output", required=True, type=Path, help="Receipt path (.md or .json)")
    args = parser.parse_args()
    if not re.fullmatch("[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", args.repo):
        parser.error("--repo must be OWNER/REPO")
    if not re.fullmatch("[0-9a-f]{40}", args.head):
        parser.error("--head must be a full lower-case Git SHA")
    if len(set(args.campaign_run)) != len(args.campaign_run):
        parser.error("A campaign run can only be supplied once")
    if args.campaign_run and not args.approval:
        parser.error("Campaign runs require --approval")

    try:
        approval = json.loads(args.approval.read_bytes()) if args.approval else None
        receipt = collect(Actions(args.repo, args.head), args.run, args.campaign_run, approval)
        output = markdown(receipt) if args.output.suffix == ".md" else json.dumps(receipt, indent=2) + "\n"
        args.output.write_text(output, encoding="utf-8")
    except (KeyError, OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"{error}\n")
    return int(any(row["status"] == "Hold" for row in receipt["bars"]))


if __name__ == "__main__":
    raise SystemExit(main())
