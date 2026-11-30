import io
import json
from pathlib import Path
import unittest
from unittest.mock import patch
from xml.etree import ElementTree
from zipfile import ZipFile

from test_collect_ci import collector, HEAD
from test_round_one import OfflineActions, RECIPE, RUN, RUNNER, zip_bytes


BASELINE_PATHS = (
    ".github/workflows/cross-platform-gpu.yml",
    ".github/workflows/foliage-conformance.yml",
    ".github/workflows/product-ci.yml",
    ".github/workflows/terrain-format.yml",
    ".github/workflows/tooling-validation.yml",
    ".github/workflows/windows-console.yml",
)
INVENTORY = json.loads(Path(__file__).with_name("candidate-cases.json").read_text())
VALID = frozenset(rid for rid in collector.NATIVE_FILES)


def trx_bytes(names):
    root = ElementTree.Element("TestRun")
    for name in names:
        ElementTree.SubElement(root, "UnitTestResult", testName=name, outcome="Passed")
    return ElementTree.tostring(root)


class CandidateArchive:
    def __init__(self, replaced):
        self.proof = {"candidate": {}}
        self.members = {}
        self.manifests = {}
        natives = {rid: RECIPE for rid in VALID}
        self.package = RECIPE, natives
        for suite, expected in INVENTORY.items():
            names = [name.replace("(candidate: True)", "(candidate: False)")
                     if replaced and "HingeAndSlider_KeepTheirJoints" in name else name for name in expected]
            self.members[f"fixtures/{suite}.trx"] = trx_bytes(names)
            paths = {f"{suite}.trx": collector.sha256(self.members[f"fixtures/{suite}.trx"])}
            for suffix in (".dll", "-adapter.dll", "-bepu.dll"):
                key = suite + suffix
                self.members[f"fixtures/{key}"] = key.encode()
                paths[key] = collector.sha256(key.encode())
            self.manifests[f"fixtures/{suite}-identity.json"] = {
                "package_sha256": RECIPE, "package_native_sha256": natives, "files": {"native": RECIPE, **paths},
            }
        trace = {"Ticks": [{"Tick": index, "Fields": [{"Path": "x", "Bits": index}]} for index in range(1, 97)],
                 "RestoredTick": 32}
        self.members["trace/recipe"] = (Path(__file__).parent.parent / "Trace/Fixtures/ordered-world.bin").read_bytes()
        self.recipe = collector.sha256(self.members["trace/recipe"])
        self.members["trace/single-1.json"] = json.dumps(trace).encode()
        self.members["trace/JoltSpike.Trace.dll"] = b"managed"
        self.members["trace/KhaozEngine.Physics.Jolt.dll"] = b"adapter"
        self.manifests["trace/identity.json"] = {
            "package_sha256": RECIPE, "package_native_sha256": natives,
            "files": {"native": RECIPE, "recipe": self.recipe, "managed": collector.sha256(b"managed"),
                      "adapter": collector.sha256(b"adapter"),
                      "single-1.json": collector.sha256(self.members["trace/single-1.json"])},
        }

    def open(self, name):
        return ZipFile(io.BytesIO(zip_bytes(self.members)))

    def manifest(self, name, archive, path, kind, job, rid):
        return self.manifests[path]

    def success(self, job):
        pass


def cloth_fixture(sizes, failed_baseline=False):
    observations, samples = [], []
    for rate in (144, 60):
        for size in sizes:
            for frame, phase in enumerate(("steady", "handoff", "replacement"), start=1321):
                controls = [("body-only", 1000000), ("full-fallback", 2000000),
                            ("mixed", 3100000 if size == 32 and len(sizes) > 1 else 2500000)]
                if size == sizes[0]:
                    controls.append(("single-cape", 1000000))
                for control, cpu in controls:
                    wearers = 1 if control == "single-cape" else size
                    refused = rate == 60 and phase == "handoff" and control == "mixed"
                    bad_base = failed_baseline and rate == 60 and phase == "handoff" and control == "body-only"
                    window = {"callerCpuNanoseconds": cpu, "callerManagedBytes": 0, "processManagedBytes": 0}
                    budget = min(16, max(1, size//2))
                    observations.append({
                        "rateHz": rate, "control": control, "frame": frame, "phase": phase, "posedWearers": wearers,
                        "refusal": "ExcessStrain" if refused else "MissingBaseline" if bad_base else None,
                        "digest": RECIPE, "swingWearers": budget-1, "heldWearers": size-budget, "replacementProof": None,
                        "handoffReferenceCertified": refused, "handoffPreservedSurface": refused, "window": window,
                        "displayProof": {"rejectedGate": {"field": "VisibleMaterialStrain", "ordinal": 385}}
                        if refused else None,
                    })
                    if not refused and not bad_base:
                        samples.append({"rateHz": rate, "cohort": control, "frame": frame, "phase": phase,
                                        "wearers": wearers, "window": window})
    return {"pass": "scoring", "fallbackHostProbes": False,
            "wholeWindowAvailable": True, "unavailablePhases": [], "wearerSearch": list(sizes),
            "observations": observations, "samples": samples}


def cloth_cost_archives(rid, run_id, recipe, *, window=1):
    from campaign import parse_ref

    ref = f"refs/heads/m3-campaign/cloth/{rid}/on/3/w{window}"
    isa = "NEON" if rid == "osx-arm64" else "SSE2"
    flags = 27 if rid == "osx-arm64" else 23
    digest = collector.sha256(recipe)
    runner = {"run": str(run_id), "attempt": "2", "job": "cost", "name": "host"}
    binary, database = b"library", b"database"
    native_hash = collector.sha256(binary)
    files = {}
    for mode in ("scoring", "attribution"):
        probes = mode == "attribution"
        audit = {"sha": HEAD, "rid": rid, "compileCommandsHash": collector.sha256(database),
                 "artifactHash": native_hash, "runner": runner, "determinism": "on", "instrumented": probes,
                 "floatingPoint": "precise/no-contraction", "instructionSet": isa}
        audit_bytes = json.dumps(audit).encode()
        approval = {"request": {"sha": HEAD, "rid": rid, "artifactHash": native_hash, "runner": runner,
                                "determinism": "on", "auditHash": collector.sha256(audit_bytes),
                                "fixtureHash": digest, "workload": "cloth", "pass": mode, "count": "3"},
                    "build": audit, "samples": 3}
        files.update({f"{mode}-audit.json": audit_bytes, f"{mode}-compile_commands.json": database,
                      f"{mode}-{collector.NATIVE_FILES[rid]}": binary, f"{mode}-managed.dll": b"managed",
                      f"{mode}-adapter.dll": b"adapter", f"{mode}-bepu.dll": b"bepu",
                      f"{mode}-runtime.txt": b"runtime", f"{mode}-fallback-host.dll": b"reference",
                      f"{mode}.json": json.dumps({"approval": approval, "binaryFlags": flags + 32 * probes,
                                                   "managedProbes": probes,
                                                   "host": {"rid": rid, "configuration": "Release"},
                                                   "mode": "measure",
                                                   "result": {"pass": mode, "fallbackHostProbes": probes,
                                                              "clothProbes": {"adapter": probes, "costTool": probes}}}).encode()})
    manifest = {"source": HEAD, "event_sha": HEAD, "input_sha256": RECIPE, "kind": "cost-cloth",
                "rid": rid, "configuration": "Release", "run": run_id, "attempt": 2,
                "job": "cost", "runner": "host", **RUNNER, "arch": rid.split("-")[1],
                "campaign": {**parse_ref(ref), "sha": HEAD, "ref": ref, "run": run_id, "attempt": 2,
                             "recipe_sha256": digest}}
    archives = {}
    for mode in ("scoring", "attribution"):
        members = {key: value for key, value in files.items() if key.startswith(mode)}
        members["recipe"] = recipe
        hashes = {key: collector.sha256(value) for key, value in members.items()}
        members["identity.json"] = json.dumps({**manifest, "files": hashes})
        archives[mode] = members
    return archives


class RoundTwoContracts(unittest.TestCase):
    def test_duplicate_bepu_row_cannot_replace_world_anchor_rebase(self):
        control = CandidateArchive(False)
        collector.verify_candidate(control, control.package, control.recipe, 96)
        invalid = CandidateArchive(True)
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.verify_candidate(invalid, invalid.package, invalid.recipe, 96)
        self.assertEqual(caught.exception.reason, "test_failed")

    def test_required_trx_archive_member(self):
        api = OfflineActions()
        with patch.object(collector, "gh", api.archive):
            control = api.artifacts(api.run, api.job_rows)
            collector.verify_package_run(control, (RECIPE, api.assets), smoke=False)
            native = next(row for row in api.rows if row["name"].startswith("m3-jolt-linux-x64-"))
            with ZipFile(io.BytesIO(api.archives[native["id"]])) as archive:
                members = {path: archive.read(path) for path in archive.namelist()}
            del members["receipt/loader.trx"]
            data = api.archives[native["id"]] = zip_bytes(members)
            native.update(digest=f"sha256:{collector.sha256(data)}", size_in_bytes=len(data))
            invalid = api.artifacts(api.run, api.job_rows)
            with self.assertRaises(collector.EvidenceError) as caught:
                collector.verify_package_run(invalid, (RECIPE, api.assets), smoke=False)
        self.assertEqual(caught.exception.reason, "missing_tests")

    def test_pr_attribution_requires_baseline_roster(self):
        rows = [{**RUN, "path": path, "id": index} for index, path in enumerate(BASELINE_PATHS, 100)]
        selected, _ = collector.select_pr_runs(RUN, rows, 7)
        self.assertEqual(len(selected), 7)
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.select_pr_runs(RUN, rows[:-1], 7)
        self.assertEqual(caught.exception.reason, "incomplete_run")

    def test_physics_approval_requires_partner_at_same_sample_count(self):
        recipe = {"physics": RECIPE}
        a = {"workload": "physics", "host": "linux-x64", "determinism": "on", "samples": 120, "windows": 1}
        b = {**a, "determinism": "off"}
        large = {**a, "samples": 240}
        doc = {"sha": HEAD, "recipe_sha256": recipe, "campaigns": [a, b, large, {**large, "determinism": "off"}]}
        self.assertEqual(len(collector.approval_entries(doc, HEAD, recipe)), 4)
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.approval_entries({**doc, "campaigns": doc["campaigns"][:-1]}, HEAD, recipe)
        self.assertEqual(caught.exception.reason, "missing_campaign")

    def test_cloth_search_reports_highest_passing_rung_and_neighbor(self):
        sizes = (1, 2, 4, 8, 16, 32)
        score = collector.cloth_score(cloth_fixture(sizes), 3)
        self.assertEqual((score["highestPassingWearers"], score["firstFailingNeighbor"]), (16, 32))

    def test_cloth_reference_exclusion_still_requires_matching_baseline(self):
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.cloth_score(cloth_fixture((1, 2, 4, 8, 16, 32), failed_baseline=True), 3)
        self.assertEqual(caught.exception.reason, "missing_tests")

    def test_smoke_grade_survives_cancelled_cloth_step(self):
        api = OfflineActions()
        api.repo = "owner/repo"
        api.run.update(conclusion="cancelled", html_url="")
        for rid in sorted(VALID):
            name = f"Test: native-smoke-{rid}"
            files = {"NativeSmoke.dll": b"managed", "KhaozEngine.Physics.Jolt.dll": b"adapter",
                     "runtime.txt": "runtime", "result.json": json.dumps({"exit": 0})}
            manifest = {
                "source": HEAD, "event_sha": "c" * 40, "pr_number": 7, "input_sha256": RECIPE,
                "kind": "smoke", "rid": rid, "configuration": "Release", "run": 12, "attempt": 2,
                "job": "native-smoke", "runner": f"host-{rid}", **RUNNER, "arch": rid.split("-")[1],
                "package_sha256": RECIPE, "package_native_sha256": api.assets,
                "files": {"native": api.assets[rid], "managed": collector.sha256(b"managed"),
                          "adapter": collector.sha256(b"adapter"), "result.json": collector.sha256(files["result.json"].encode())},
            }
            api.add(f"smoke-{rid}", {**files, "identity.json": json.dumps(manifest)})
            api.job_rows.append({"id": len(api.job_rows)+1, "name": name, "head_sha": HEAD, "run_id": 12,
                                 "run_attempt": 2, "runner_name": f"host-{rid}",
                                 "conclusion": "cancelled" if rid == "osx-arm64" else "success"})
        with patch.object(collector, "gh", api.archive):
            evidence = api.artifacts(api.run, api.job_rows)
            collector.verify_package_run(evidence, (RECIPE, api.assets), smoke=True)
            self.assertEqual(evidence.proof["smoke-osx-arm64"]["smoke_step_exit"], 0)
            with (patch.object(collector, "recipe_blob",
                               side_effect=lambda _, path: Path(path).read_bytes()),
                  patch.object(collector, "validate_feed", return_value=(RECIPE, api.assets)),
                  patch.object(api, "attribution",
                               side_effect=collector.EvidenceError("incomplete_run", "Incomplete timing roster"))):
                receipt = collector.collect(api, 12, [])
            bar = receipt["bars"][3]
            self.assertEqual(bar["status"], "Hold")
            self.assertEqual(bar["package_smoke"]["status"], "Pass")
            self.assertEqual(receipt["runs"]["12"]["artifacts"]["smoke-osx-arm64"]["smoke_step_exit"], 0)

    def test_executed_campaign_recipe_is_verified_against_approval(self):
        api = OfflineActions()
        api.rows.clear()
        api.archives.clear()
        api.run.update(event="push", head_branch="m3-campaign/cloth/linux-x64/on/3/w1",
                       path=".github/workflows/m3-jolt-campaign.yml")
        recipe = b'{"cpuBudgetMilliseconds":2}'
        digest = collector.sha256(recipe)
        jobs = [{"id": 1, "name": "Test: cost-cloth-linux-x64-on", "head_sha": HEAD, "run_id": 12,
                 "run_attempt": 2, "runner_name": "host", "conclusion": "success"},
                {"id": 2, "name": "Scope", "head_sha": HEAD, "run_id": 12,
                 "run_attempt": 2, "runner_name": "scope", "conclusion": "success"}]
        name = "cost-cloth-linux-x64-on"
        for failure, reason in ((None, None), ("tampered-recipe", "wrong_fixture"), ("missing-scoring", "missing_tests"),
                                ("missing-attribution", "missing_attribution")):
            with self.subTest(failure=failure):
                api.rows.clear()
                api.archives.clear()
                archives = cloth_cost_archives("linux-x64", 12, recipe)
                scoring, attribution = archives["scoring"], archives["attribution"]
                if failure == "tampered-recipe":
                    scoring["recipe"] = b'{"cpuBudgetMilliseconds":3}'
                if failure == "missing-scoring":
                    del scoring["scoring.json"]
                api.add(f"{name}-scoring", scoring)
                if failure != "missing-attribution":
                    api.add(name, attribution)
                else:
                    jobs[0]["conclusion"] = "cancelled"
                with patch.object(collector, "gh", api.archive):
                    evidence = api.artifacts(api.run, jobs)
                    evidence.recipe = digest
                    if reason:
                        with self.assertRaises(collector.EvidenceError) as caught:
                            collector.verify_cost(evidence, "cloth", "linux-x64", "on", digest)
                        self.assertEqual(caught.exception.reason, reason)
                        if failure == "missing-attribution":
                            observed = evidence.proof[f"{name}-scoring"]["observed"]
                            self.assertEqual(observed["scoring"]["approval"]["request"]["pass"], "scoring")
                        else:
                            observed = evidence.proof[name]["observed"]
                            self.assertEqual(observed["attribution"]["approval"]["request"]["pass"], "attribution")
                    else:
                        self.assertEqual(set(collector.verify_cost(evidence, "cloth", "linux-x64", "on", digest)),
                                         {"scoring", "attribution"})

    def test_superseded_spike_occupancy_adds_to_scored_union(self):
        from datetime import datetime, timedelta, timezone

        def instant(seconds):
            return (datetime(2026, 11, 30, tzinfo=timezone.utc) + timedelta(seconds=seconds)).isoformat()

        baseline = [{**RUN, "path": path, "id": index, "check_suite_id": index}
                    for index, path in enumerate(BASELINE_PATHS, 100)]
        old = {**RUN, "id": 11, "check_suite_id": 11, "conclusion": "cancelled"}
        rows = [RUN, *baseline, old]
        jobs = {}
        for run in rows:
            start, end, created = ((0, 30, 0) if run is RUN else (20, 50, 0) if run is old else
                                   (60, 90, 10) if run is baseline[0] else (5, 20, 0))
            jobs[run["id"]] = {"id": run["id"], "name": "job", "runner_name": "host",
                               "conclusion": "success", "check_run_url": f"checks/{run['id']}",
                               "labels": ["macos-26"], "created_at": instant(created),
                               "started_at": instant(start), "completed_at": instant(end)}

        class Timeline:
            head = HEAD

            def pr_number(self, run):
                return 7

            def event_sha(self, run, number):
                return HEAD

            def get(self, path):
                return {"head_sha": HEAD}

            def jobs(self, run):
                return [jobs[run["id"]]]

            def pages(self, path, key):
                if key == "workflow_runs":
                    return rows
                if key == "jobs":
                    index = int(path.split("/")[2])
                    return [jobs[index]]
                suite = int(path.split("/")[1])
                index = 12 if suite == 13 else suite
                return [{**jobs[index], "status": "completed", "head_sha": HEAD, "app": {"slug": "github-actions"}}]

        result = collector.attribution(Timeline(), RUN)
        self.assertEqual(result["terminal_queue_overlap_seconds"], 40)
        self.assertEqual(result["direct_extension_seconds"], 5)
        self.assertEqual(result["known_background_overlap"]["seconds"], 0)

    def test_physics_flag_deltas_preserve_each_approved_batch_size(self):
        from types import SimpleNamespace
        from evidence_checks import NATIVE, PHASES, WINDOW

        approved = []
        for samples in (1, 2):
            for variant in ("on", "off"):
                name = f"cost-physics-linux-x64-{variant}"
                run = SimpleNamespace(campaign={"host": "linux-x64", "determinism": variant, "window": 1,
                                                "samples": samples},
                                      proof={name: {"manifests": {"identity.json": {
                                          "image": "ubuntu", "image_version": "1"}}}})
                timings, details, observations, cold = [], [], [], []
                body = {field: 1 for field in WINDOW}
                for case in ("tile", "active-dynamics"):
                    for backend in ("Bepu", "Jolt"):
                        detail = {"cost": {**body, "nativeAllocatedBytes": 1, "workerCpuNanoseconds": None},
                                  "unmanaged": {"kind": "observed" if backend == "Jolt" else "not-applicable",
                                                "reason": "Adapter counters"},
                                  "native": {field: 1 for field in NATIVE} if backend == "Jolt" else None}
                        observations.append({"case": case, "backend": backend, "digest": RECIPE})
                        cold.append({"case": case, "backend": backend, **detail})
                    for offset in range(samples):
                        for backend in (("Bepu", "Jolt") if offset % 2 == 0 else ("Jolt", "Bepu")):
                            identity = {"case": case, "backend": backend, "tick": 120+offset}
                            timings.append({**identity, "wallTicks": 100 if backend == "Bepu" else 80})
                            matching = next(row for row in cold if row["case"] == case and row["backend"] == backend)
                            details.append({**matching, **identity, **{field: 1 for field in PHASES}})
                approved.append((run, {
                    "scoring": {"clockFrequencyHz": 1000000000, "host": {"rid": "linux-x64"},
                                "result": {"scoringSamples": timings, "matched": True, "observations": observations}},
                    "attribution": {"result": {"attributionSamples": details, "matched": True,
                                                "observations": observations, "coldWork": cold, "firstUse": [
                                                    {"backend": backend, "cost": body} for backend in ("Bepu", "Jolt")]}},
                }))
        deltas = {}
        collector.grade_physics(approved, 120, deltas)
        self.assertEqual(set(deltas), {
            "linux-x64/tile/1/w1", "linux-x64/tile/2/w1",
            "linux-x64/active-dynamics/1/w1", "linux-x64/active-dynamics/2/w1",
        })

    def test_collection_rejects_partial_campaign_attempt(self):
        self.assert_campaign_attempt_rejected(stale=False)

    def test_collection_rejects_stale_campaign_attempt_with_complete_roster(self):
        self.assert_campaign_attempt_rejected(stale=True)

    def assert_campaign_attempt_rejected(self, stale):
        root = Path(__file__).resolve().parents[3]
        recipes = {key: (root / path).read_bytes() for key, path in collector.FIXTURES.items()}
        names = {"Package / Package: native", "Test: native-lint", "Test: native-asan",
                 "Test: packaged candidate fixtures", "Test: cloth-qualification",
                 "Test: cloth-qualification-linux-arm64", "Test: cloth-qualification-win-x64"}
        names.update(f"Package / Build: native-{rid}" for rid in VALID)
        names.update(f"Test: native-smoke-{rid}" for rid in VALID)

        class Attempt(collector.Actions):
            def __init__(self, stale):
                self.repo, self.head, self.input_sha256 = "owner/repo", HEAD, RECIPE
                self.prefix, self.stale = "repos/owner/repo", stale

            def workflow(self, identifier, event):
                run = {**RUN, "id": identifier, "event": event, "html_url": ""}
                if event == "push":
                    run.update(head_branch="m3-campaign/cloth/linux-x64/on/3/w1")
                return run

            def jobs(self, run):
                if run["event"] == "push":
                    present = ("Scope", "Test: cost-cloth-linux-x64-on") if self.stale else ("Scope",)
                else:
                    present = names
                return [{"name": name, "conclusion": "success", "run_id": run["id"],
                         "run_attempt": 1 if self.stale and name == "Scope" else 2} for name in present]

            def artifacts(self, run, jobs):
                return collector.RunArtifacts(self, run, jobs, [])

            def attribution(self, run, *args):
                return {"attributed_upper_bound_seconds": 0}

        approval = {"sha": HEAD, "recipe_sha256": {key: collector.sha256(data) for key, data in recipes.items()},
                    "campaigns": [{"workload": "cloth", "host": "linux-x64", "determinism": "on", "samples": 3, "windows": 1}]}

        by_path = {path: recipes[key] for key, path in collector.FIXTURES.items()}
        with patch.object(collector, "recipe_blob", side_effect=lambda _, path: by_path[path]):
            receipt = collector.collect(Attempt(stale), 12, [13], approval)
        bar = next(row for row in receipt["bars"] if row["bar"] == 6)
        self.assertEqual(bar["status"], "Hold")
        self.assertEqual(bar["reason"], "incomplete_run")
        self.assertEqual(receipt["runs"]["13"]["campaign_failure"]["reason"], "incomplete_run")
