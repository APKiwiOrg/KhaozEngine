#!/usr/bin/env python3
"""Exercise what Product CI reuses, takes over and reports of the native builds against a fake GitHub."""

from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from urllib.parse import quote

from side_by_side import SideBySide
from native_object_fixture import MAC_NOTICE_INPUTS, RID, SCRIPTS, Fixture
import native_object_policy as policy
from packed_gpu_gate_workflows import Document
from native_stage import LIBRARIES, library_path, read_inventory, write_inventory

LINUX = ["linux-x64", "linux-arm64"]
OWN, BASE = "refs/pull/7/merge", "refs/heads/feature/base#7"
QUEUE = "refs/heads/gh-readonly-queue/main/pr-7-abc"


class SwitchTests(Fixture):
    def setUp(self):
        super().setUp()
        self.publish_library_runs()
        self.publish_entries()

    def publish_entries(self, *refs):
        """What GitHub counts under the prefix of the object caches for each ref, one entry for each one named."""
        for ref in {OWN, BASE, QUEUE, "refs/heads/main", *refs}:
            (self.host / (policy.CACHE_ENTRIES + quote(ref)).replace("/", "_")).write_text(
                json.dumps({"total_count": refs.count(ref)}))

    def publish_library_runs(self, *runs, total=None):
        """Dispatch runs of main, each with the conclusion of its byte check jobs, newest last. "first" holds those that
        a rerun replaced."""
        listed = []
        for number, (conclusion, checks, *changes) in enumerate(runs):
            run = dict(id=900 + number, run_attempt=1, head_sha=self.commit, head_branch="main",
                       event="workflow_dispatch", status="completed" if conclusion else "in_progress",
                       conclusion=conclusion, display_title=policy.CLEAN_TITLE,
                       head_repository=dict(full_name="APKiwiOrg/KhaozEngine"))
            run.update(*changes)
            completed = (datetime.now(timezone.utc) - timedelta(days=run.get("age", 1))).isoformat()
            marker = {"no-partner": policy.NO_PARTNER_STEP, "different": "Record a Mac object difference"}
            replaced = run.pop("first", checks)
            for attempt in range(1, run["run_attempt"] + 1):
                found = checks if attempt == run["run_attempt"] else replaced
                jobs = [dict(id=run["id"] * 10 + index, run_id=run["id"], run_attempt=attempt, head_sha=run["head_sha"],
                             name=f"Test: native-object-bytes-{rid}", completed_at=completed,
                             conclusion={"no-partner": "success", "different": "failure"}.get(check, check),
                             steps=[dict(name=marker[check], conclusion="success")] if check in marker else [])
                        for index, (rid, check) in enumerate(zip(policy.COMPARED_RIDS, found))]
                (self.host / f"actions_runs_{run['id']}_attempts_{attempt}_jobs?per_page=100").write_text(
                    json.dumps(dict(total_count=len(jobs), jobs=jobs)))
            # GitHub leaves an unfinished run, and so one that is being rerun, out of a listing of completed runs.
            if run["status"] == "completed" or "status=completed" not in policy.LIBRARY_RUNS:
                listed.insert(0, run)
        (self.host / policy.LIBRARY_RUNS.replace("/", "_")).write_text(
            json.dumps(dict(total_count=len(listed) if total is None else total, workflow_runs=listed)))

    def switch(self, event="pull_request", issues=None, **environment):
        if issues is not None:
            (self.host / "issues").write_text(json.dumps(issues))
        environment = {"GITHUB_REF": OWN, "GITHUB_BASE_REF": "main", **environment}
        outputs = self.run_script("switch", GITHUB_EVENT_NAME=event, IMAGE_HASH="abc123", **environment)
        self.assertEqual("abc123", outputs["hash"])
        return json.loads(outputs["reuse"])

    def test_only_pull_requests_and_merge_groups_reuse(self):
        for event, expected in (("pull_request", LINUX), ("merge_group", LINUX), ("push", []), ("schedule", []),
                                ("workflow_dispatch", [])):
            with self.subTest(event):
                self.assertEqual(expected, self.switch(event, issues=[]))

    def test_an_open_switch_issue_turns_reuse_off(self):
        for case, issues, expected in (
            ("one platform", [{"title": "Cache off for linux-x64"}], ["linux-arm64"]),
            ("both", [{"title": "linux-arm64 differs"}, {"title": "linux-x64 differs"}], []),
            ("no platform in the title", [{"title": "Look into the cache"}], []),
            ("a pull request is no issue", [{"title": "Fix linux-x64", "pull_request": {}}], LINUX),
            ("a full page may hide one", [{"title": "linux-x64"}] * 100, []),
        ):
            with self.subTest(case):
                self.assertEqual(expected, self.switch(issues=issues))

    def test_a_switch_that_cannot_be_read_compiles_everything(self):
        self.assertEqual([], self.switch())

    def test_the_newest_library_run_must_have_confirmed_a_platform(self):
        green, red = ("success", "success"), ("failure", "success")
        passed, failed = ("success", green), ("failure", red)
        for case, runs, expected in (
            ("green", [failed, passed], LINUX),
            ("red", [passed, failed], ["linux-arm64"]),
            ("skipped after a failed build", [passed, ("failure", ("skipped", "success"))], ["linux-arm64"]),
            ("skipped where nothing failed", [("success", ("skipped", "success"))], LINUX),
            ("cancelled", [passed, ("cancelled", ("cancelled", "cancelled"))], []),
            ("replaced while it waited", [failed, ("cancelled", ())], ["linux-arm64"]),
            ("another dispatch is no verdict", [passed, ("failure", red, {"display_title": "Product CI"})], LINUX),
            ("a red one is being rerun", [passed, (None, (None, "success"), {"run_attempt": 2})], []),
            ("the rerun of a red one was replaced while it waited", [passed, ("cancelled", (), {"run_attempt": 2})], []),
            ("a newer one runs for the first time", [failed, (None, (None, "success"))], ["linux-arm64"]),
        ):
            with self.subTest(case):
                self.publish_library_runs(*runs)
                self.assertEqual(expected, self.switch(issues=[]))

    def test_mac_verdict_uses_comparisons_through_carries_and_missing_partners(self):
        (self.host / "issues").write_text("[]")
        for result, expected in (("success", "true"), ("failure", "false"), ("cancelled", "false")):
            with self.subTest(result=result):
                self.publish_library_runs(
                    (result, ("success", "success", result)),
                    ("success", ("success", "success", "no-partner")),
                    ("failure", ("success", "success", "skipped"), {"display_title": policy.CARRY_TITLE}))
                outputs = self.run_script("switch", GITHUB_EVENT_NAME="pull_request", GITHUB_REF=OWN, IMAGE_HASH="version")
                self.assertEqual(expected, outputs["mac-reuse"])
                self.assertEqual(LINUX, json.loads(outputs["reuse"]))

        self.publish_library_runs(("success", ("success", "success", "success")))
        for foreign, issues in ((True, []), (False, [{"title": f"Cache off for {policy.MAC_RID}"}])):
            with self.subTest(foreign=foreign, issues=issues):
                self.publish_entries(*([OWN] if foreign else []))
                (self.host / "issues").write_text(json.dumps(issues))
                outputs = self.run_script("switch", GITHUB_EVENT_NAME="pull_request", GITHUB_REF=OWN, IMAGE_HASH="version")
                self.assertEqual("false", outputs["mac-reuse"])

    def test_mac_reuse_requires_a_recent_equal_comparison_without_a_later_red_one(self):
        (self.host / "issues").write_text("[]")
        def checks(mac):
            return "success", "success", mac

        equal, red = ("success", checks("success"), {"age": 2}), checks("different")
        rerun = {"run_attempt": 2, "first": red}
        for case, runs, allowed in (
            ("none", [], False),
            ("an old equal one", [("success", checks("success"), {"age": 7.1})], False),
            ("an equal one", [("success", checks("success"), {"age": 6.9})], True),
            ("a later red one", [equal, ("failure", red)], False),
            ("the red one is being rerun", [equal, (None, checks(None), rerun)], False),
            ("the rerun of the red one was cancelled", [equal, ("cancelled", checks("cancelled"), rerun)], False),
            ("the run was cancelled after its red comparison", [equal, ("cancelled", red)], False),
            ("the rerun of the red one was equal", [equal, ("success", checks("success"), rerun)], True),
            ("only an equal one of a cancelled run", [("cancelled", checks("success"))], False),
            ("only an equal one whose rerun was cancelled",
             [("cancelled", checks("cancelled"), {"run_attempt": 2, "first": checks("success")})], False),
            ("a later run was cancelled before its comparison", [equal, ("cancelled", checks("cancelled"))], True),
            ("a later run is in its first attempt", [equal, (None, checks(None))], True),
        ):
            with self.subTest(case):
                self.publish_library_runs(*runs)
                outputs = self.run_script("switch", GITHUB_EVENT_NAME="pull_request", GITHUB_REF=OWN, IMAGE_HASH="version")
                self.assertIs(allowed, json.loads(outputs["mac-reuse"]))

    def test_a_night_needs_a_finished_comparison_of_current_inputs_and_refreshes_an_old_equal_one(self):
        def run(check, **changes):
            return "failure" if check == "different" else check, ("success", "success", check), changes

        equal = run("success", age=2)
        for case, runs, expected in (
            ("no partner", [run("no-partner")], True), ("unreadable", [run("failure")], True),
            ("cancelled", [run("cancelled")], True), ("carried", [run("success", display_title=policy.CARRY_TITLE)], True),
            ("equal, with its partner about to expire", [run("success", age=4.1)], True),
            ("unreadable after an equal one", [equal, run("failure")], True),
            ("different after an equal one", [equal, run("different")], False), ("different", [run("different")], False),
            ("equal", [run("success", age=3.9)], False),
        ):
            with self.subTest(case):
                self.publish_library_runs(*runs)
                self.assertIs(expected, json.loads(self.run_script("mac-night")["build"]))
        self.another_tree()
        self.assertEqual("false", self.run_script("mac-night")["build"])
        (self.repo / "native/input.txt").write_text("New source")
        self.git("add", "native/input.txt")
        self.git("commit", "-qm", "Change native")
        self.assertEqual("true", self.run_script("mac-night")["build"])
        self.publish_library_runs(equal, run("different", head_sha=self.git("rev-parse", "HEAD")))
        self.assertEqual("false", self.run_script("mac-night")["build"])
        self.git("revert", "--no-edit", "HEAD")
        self.assertEqual("true", self.run_script("mac-night")["build"])

    def test_mac_lookup_does_not_read_the_older_linux_only_library_jobs(self):
        self.publish_library_runs(("success", ("success", "success"), {"display_title": policy.RUN_TITLE}),
                                  ("success", ("success", "success", "no-partner")))
        (self.host / "actions_runs_900_attempts_1_jobs?per_page=100").unlink()
        self.assertEqual("true", self.run_script("mac-night")["build"])

    def test_the_night_names_a_red_comparison_and_the_last_equal_run(self):
        self.publish_library_runs(("success", ("success", "success", "success")), ("failure", ("success", "success", "different")))
        (self.host / "issues").write_text("[]")
        endpoint = f"actions/workflows/native-library.yml/runs?head_sha={self.commit}&event=push&branch=main"
        (self.host / endpoint.replace("/", "_")).write_text('{"workflow_runs": [{"id": 42}]}')
        mac_cache = f"actions/caches?key={policy.cache_prefix('build', policy.MAC_RID)}&ref=refs/heads/main"
        (self.host / mac_cache.replace("/", "_")).write_text('{"actions_caches": []}')
        self.run_script("mac-night", "--report")
        summary = self.summary.read_text()
        self.assertIn("/actions/runs/900)", summary)
        self.assertIn("/actions/runs/901)", summary)
        self.assertIn(self.commit[:12], summary)

    def test_an_entry_that_the_run_would_restore_before_that_of_main_turns_reuse_off(self):
        group = {"event": "merge_group", "GITHUB_REF": QUEUE, "GITHUB_BASE_REF": ""}
        stacked = {"GITHUB_BASE_REF": BASE.removeprefix("refs/heads/")}
        for case, ref, environment, expected in (
            ("of main", "refs/heads/main", {}, LINUX),
            ("of main, for a pull request on another branch", "refs/heads/main", stacked, LINUX),
            ("of another pull request", "refs/pull/8/merge", {}, LINUX),
            ("of a branch the pull request is not based on", BASE, {}, LINUX),
            ("of this pull request", OWN, {}, []),
            ("of the branch the pull request is based on", BASE, stacked, []),
            ("of this merge group", QUEUE, group, []),
        ):
            with self.subTest(case):
                self.summary.write_text("")
                self.publish_entries(ref)
                self.assertEqual(expected, self.switch(issues=[], **environment))
                self.assertEqual(not expected, ref in self.summary.read_text())

    def test_a_source_of_the_switch_that_cannot_be_read_compiles_everything(self):
        def jobs_lost():
            self.publish_library_runs(("success", ("success", "success")))
            next(self.host.glob("actions_runs_900_*")).unlink()

        for case, spoil in (
            ("the runs", lambda: (self.host / policy.LIBRARY_RUNS.replace("/", "_")).unlink()),
            ("its jobs", jobs_lost),
            ("older than the listed runs", lambda: self.publish_library_runs(total=101)),
            ("the entries", lambda: (self.host / (policy.CACHE_ENTRIES + OWN).replace("/", "_")).unlink()),
        ):
            with self.subTest(case):
                self.publish_library_runs()
                self.publish_entries()
                spoil()
                self.assertEqual([], self.switch(issues=[]))


class TakeOverTests(Fixture):
    def take_over(self):
        destination = self.temp / "taken"
        shutil.rmtree(destination, ignore_errors=True)
        outputs = self.run_script("takeover", str(destination))
        return json.loads(outputs["rids"]), json.loads(outputs["producers"]), destination

    def verify(self, stage, rid, producers, code=0):
        self.run_script("verify-takeover", "--rid", rid, "--producers", json.dumps(producers), str(stage), code=code)

    def test_a_stage_of_the_same_tree_is_taken_over_into_the_package_of_this_commit(self):
        landing = self.stage("landing")
        entries = read_inventory(landing)
        entries[policy.MAC_RID]["reused_objects"] = 5
        write_inventory(landing, entries)
        self.publish_pull_request(landing, run_id=42)
        rids, producers, destination = self.take_over()
        self.assertEqual(["osx-arm64", "win-x64"], rids)
        self.assertEqual({rid: {"run": 42, "attempt": 1} for rid in rids}, producers)
        parts = self.temp / "parts"
        fresh = self.stage("fresh")
        for rid in LIBRARIES:
            if rid in rids:
                self.verify(destination / rid, rid, producers)
            source = destination / rid if rid in rids else self.part(fresh, rid)
            shutil.copytree(source, parts / f"khaoz-native-stage-{rid}")
        merged = self.temp / "merged"
        subprocess.run([sys.executable, "-B", "native/scripts/check-stage.py", str(merged), "--merge-parts",
                        str(parts), "--domains=" + ";".join(read_inventory(fresh)[RID]["domains"])],
                       cwd=self.repo, check=True, capture_output=True, env=self.env)
        entries = read_inventory(merged)
        self.assertEqual({self.commit}, {entry["source"]["commit"] for entry in entries.values()})
        self.assertEqual(5, entries[policy.MAC_RID]["reused_objects"])
        for rid in rids:
            origin = entries[rid]["taken_over"]
            self.assertEqual((42, 1), (origin["run"], origin["attempt"]))
            self.assertNotEqual(self.commit, origin["commit"])
        self.run_script("world-data", "--rid", "win-x64", "--producers", json.dumps(producers))

    def test_a_stage_of_another_tree_with_the_same_native_inputs_is_built_again(self):
        stage = self.stage("landing")
        self.publish(stage, run_id=42)
        self.another_tree()
        self.assertEqual([], self.take_over()[0])
        self.verify(self.part(stage, "win-x64"), "win-x64", {"win-x64": {"run": 42, "attempt": 1}}, code=1)

    def test_a_newer_stage_of_another_tree_does_not_hide_one_that_fits(self):
        fitting = self.stage("fitting")
        first = self.commit
        self.another_tree()
        self.commit = self.git("rev-parse", "HEAD")
        self.publish(self.stage("other"), run_id=42, day=3)
        self.git("revert", "--no-edit", self.commit)
        self.publish(fitting, run_id=40, commit=first, day=1)
        rids, producers, _ = self.take_over()
        self.assertEqual({"osx-arm64": 40, "win-x64": 40}, {rid: producers[rid]["run"] for rid in rids})

    def test_a_stage_with_reused_objects_is_built_again(self):
        stage = self.stage("reused")
        inventory = read_inventory(stage)
        inventory["win-x64"]["reused_objects"] = 2
        write_inventory(stage, inventory)
        self.publish(stage, run_id=42)
        self.assertEqual([policy.MAC_RID], self.take_over()[0])

    def test_mac_objects_require_the_exact_successful_landing_and_its_logged_archive(self):
        cache = self.temp / "mac-native-objects"
        object_path = "a/b/" + "c" * 38
        archive_name = f"native-objects-build-{policy.MAC_RID}"
        for fault in ("none", "fork", "other tree", "wrong receipt", "changed archive", "advanced main", "upload failed", "replaced attempt"):
            with self.subTest(fault=fault):
                self.withdraw_runs()
                shutil.rmtree(cache, ignore_errors=True)
                stage = self.stage(f"stage-{fault}")
                jobs = self.publish_pull_request(stage, run_id=42)
                if fault == "fork":
                    self.spoil(jobs, "comes from a fork")
                entry = read_inventory(stage)[policy.MAC_RID]
                source = entry["source"] if fault != "wrong receipt" else {**entry["source"], "commit": self.commit}
                digest = "a" * 64
                receipt = {"rid": policy.MAC_RID, "source": source, "reused_objects": 0,
                           "mac_toolchain": {"digest": digest}, "notice_inputs": MAC_NOTICE_INPUTS}
                archive = self.publish_upload(42, jobs[f"Build: native-{policy.MAC_RID}"], archive_name,
                                              {object_path: "compiled", "qualified-build.json": json.dumps(receipt)},
                                              conclusion="failure" if fault == "upload failed" else "success")
                if fault == "changed archive":
                    archive.write_bytes(archive.read_bytes() + b"x")
                if fault == "replaced attempt":
                    metadata_key = "actions_runs_42"
                    metadata = dict(json.loads((self.host / metadata_key).read_text()), run_attempt=2)
                    (self.host / "actions_runs_42_attempts_2").write_text(json.dumps(metadata))
                    replacement = dict(run_id=42, run_attempt=2, head_sha=metadata["head_sha"], id=4242,
                                       name=f"Build: native-{policy.MAC_RID}", status="completed", conclusion="success")
                    (self.host / "actions_runs_42_attempts_2_jobs?per_page=100").write_text(
                        json.dumps(dict(total_count=1, jobs=[replacement])))
                    archive.with_name(f"{archive.name}.advance").write_text(json.dumps({metadata_key: metadata}))
                if fault == "other tree":
                    self.another_tree()
                main = self.git("rev-parse", "HEAD") if fault != "advanced main" else source["commit"]
                (self.host / "git_ref_heads_main").write_text(json.dumps({"object": {"sha": main}}))
                result = self.run_script("promote-mac", str(cache), code=int(fault != "none"))
                if fault == "none":
                    self.assertEqual({"toolchain": digest}, result)
                    self.assertEqual("compiled", (cache / object_path).read_text())
                    self.assertTrue((cache / "cache.sha256").is_file())
                    self.assertFalse((cache / "qualified-build.json").exists())
                else:
                    self.assertEqual({}, result)
                    self.assertFalse(cache.exists())
                if fault == "other tree":
                    self.git("switch", "--detach", self.commit)
                if fault == "upload failed":
                    self.assertIn(policy.MAC_RID, self.take_over()[0])

    def test_no_stage_builds_both(self):
        self.assertEqual([], self.take_over()[0])

    def test_the_world_data_result_needs_the_passing_job_of_that_run_and_attempt(self):
        jobs = self.publish(self.stage("landing"), run_id=42)
        listing = self.host / "actions_runs_42_attempts_1_jobs?per_page=100"
        recorded = json.loads(listing.read_text())
        args = ("world-data", "--rid", "win-x64", "--producers", '{"win-x64": {"run": 42, "attempt": 1}}')
        self.run_script(*args)
        world_data = next(job for job in recorded["jobs"] if job["id"] == jobs["Test: native-worlddata-win-x64"])
        for case, changes in (("failed", {"conclusion": "failure"}), ("skipped", {"conclusion": "skipped"}),
                              ("renamed", {"name": "Test: native-worlddata-linux-x64-copy"})):
            with self.subTest(case):
                original = dict(world_data)
                world_data.update(changes)
                listing.write_text(json.dumps(recorded))
                self.run_script(*args, code=1)
                world_data.clear()
                world_data.update(original)


class ReportTests(unittest.TestCase):
    """The maintenance of main after a library run, with the findings of that run as untrusted data."""

    CACHES = "actions/caches?ref=refs/heads/main"
    OLDER = {2, 3, 4, 12, 13, 14, 102, 103, 104, 112, 113, 114}

    GH = """#!{python}
import json, os, sys
from pathlib import Path

args = sys.argv[1:]
host = Path(os.environ['FIXTURE_HOST'])
call = list(args)
if '--body-file' in args:
    call.append(Path(args[args.index('--body-file') + 1]).read_text())
with (host / 'calls').open('a') as stream:
    print(json.dumps(call), file=stream)
if args[:1] == ['api']:
    name = args[-1].removeprefix('repos/APKiwiOrg/KhaozEngine/').split('&sort')[0].replace('/', '_')
    if 'DELETE' in args:
        response = host / name
        status = json.loads(response.read_text()) if response.exists() else 204
        if '--include' in args and status:
            print(f'HTTP/2.0 {{status}}')
        sys.exit(int(status != 204))
    elif name.startswith('actions_caches?'):
        pages = json.loads((host / name).read_text())
        if pages is None:
            sys.exit(1)
        print(json.dumps((pages if '--paginate' in args else pages[:1]) if '--slurp' in args else pages[0]))
    else:
        print((host / name).read_text() if (host / name).exists() else json.dumps([]) if name.startswith('issues') else
              json.dumps(dict(workflow_runs=[], jobs=[])))
"""

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name).resolve()
        self.host = self.temp / "github"
        self.findings = self.temp / "findings"
        for folder in (self.host, self.findings, self.temp / "bin"):
            folder.mkdir()
        gh = self.temp / "bin/gh"
        gh.write_text(self.GH.format(python=sys.executable))
        gh.chmod(0o755)
        self.git("init", "-q")
        self.good = self.commit("Start")
        self.commit("Merge pull request #12 from someone/@everyone-look")
        self.head = self.commit("Merge pull request #13 from someone/branch")
        self.entries = []
        for job in ("build", "worlddata"):
            for offset, rid in enumerate(LINUX):
                start = 100 * offset + (10 if job == "worlddata" else 0)
                prefix = policy.cache_prefix(job, rid)
                self.entries.extend(self.cache(start + age, prefix, age) for age in (1, 2, 3, 4))
        self.list_caches(self.entries)

    def cache(self, identifier, prefix, age, *, digest="a" * 64, ref="refs/heads/main"):
        return dict(id=identifier, key=f"{prefix}{digest}-{identifier}", ref=ref,
                    created_at=f"2026-12-30T{10 - age:02}:00:00.5Z")

    def download(self, identifier, prefix, age, *, digest="a" * 64, restored=True, version="1", ref="refs/heads/main"):
        entry = dict(self.cache(identifier, prefix, age, ref=ref), key=prefix + digest, version=version)
        return dict(entry, last_accessed_at="2026-12-31T10:00:00.5Z" if restored else entry["created_at"])

    def list_caches(self, *pages, total=None):
        if total is None:
            total = sum(map(len, pages))
        self.answer(self.CACHES, [dict(total_count=total, actions_caches=entries) for entries in pages])

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
             "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args], cwd=self.temp, text=True).strip()

    def commit(self, subject):
        self.git("commit", "-qm", subject, "--allow-empty")
        return self.git("rev-parse", "HEAD")

    def answer(self, endpoint, value):
        (self.host / endpoint.replace("/", "_")).write_text(json.dumps(value))

    def finding(self, platform=RID, status="different", **changes):
        rid = platform
        record = {"rid": rid, "status": status, "commit": self.head,
                  "differences": [library_path(rid)] if status == "different" else [],
                  "partner": {"run": 7, "attempt": 1, "commit": self.good, "reused_objects": 40}, **changes}
        folder = self.findings / f"native-object-compare-{rid}"
        folder.mkdir(exist_ok=True)
        (folder / f"native-object-compare-{rid}.json").write_text(json.dumps(record))

    def report(self, code=0, ended="2026-12-30T09:30:00Z", done=None, run="900"):
        output = self.temp / "output"
        output.write_text("")
        (self.host / "calls").unlink(missing_ok=True)
        result = subprocess.run(
            [sys.executable, "-B", str(SCRIPTS / "native-object-report.py"), str(self.findings)], cwd=self.temp,
            env={**os.environ, "PATH": f"{self.temp / 'bin'}{os.pathsep}{os.environ['PATH']}",
                 "FIXTURE_HOST": str(self.host), "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine",
                 "LIBRARY_RUN_ID": run, "LIBRARY_HEAD_SHA": self.head, "LIBRARY_ENDED": ended,
                 "GITHUB_OUTPUT": str(output), "PYTHONDONTWRITEBYTECODE": "1"},
            capture_output=True, text=True, timeout=60)
        self.assertEqual(code, result.returncode, result.stdout + result.stderr)
        self.assertEqual("done=true\n" if run and (code == 0 or done) else "", output.read_text())
        return self.calls()

    def calls(self):
        calls = [json.loads(line) for line in (self.host / "calls").read_text().splitlines()]
        return calls, {int(call[-1].rpartition("/")[2]) for call in calls if "DELETE" in call}

    def opened(self, calls):
        return [call for call in calls if call[:2] in (["issue", "create"], ["issue", "comment"])]

    def test_without_a_difference_the_newest_entry_of_each_family_stays(self):
        for case, changes in (
            ("equal", {"status": "equal"}),
            ("no partner", {"status": "no-partner", "partner": None}),
            ("unreadable", {"status": "unreadable", "partner": None}),
            ("unreadable behind an older partner", {"status": "unreadable"}),
            ("a red run without findings", None),
        ):
            with self.subTest(case):
                shutil.rmtree(self.findings)
                self.findings.mkdir()
                if changes:
                    self.finding(**changes)
                calls, deleted = self.report()
                self.assertEqual(self.OLDER, deleted)
                self.assertEqual([], self.opened(calls))

    def test_retention_keeps_the_newest_across_keys_and_ignores_other_families_and_refs(self):
        native = policy.cache_prefix("build", RID)
        mac = policy.cache_prefix("build", policy.MAC_RID)
        shader = "shader-stages-v1-Linux-X64-"
        sanitizer = policy.SANITIZER_CACHE_PREFIX
        for case, entries, expected in (
            ("a newer native key", [self.cache(501, native, 0, digest="b" * 64)], {1}),
            ("another ref", [self.cache(502, native, 5, ref=OWN)], set()),
            ("an adjacent native family", [self.cache(503, native + "extra-", 5)], set()),
            ("shader keys", [self.cache(504, shader, 2), self.cache(505, shader, 1, digest="b" * 64)], {504}),
            ("an adjacent shader family", [self.cache(506, shader, 2), self.cache(507, shader + "extra-", 5)], set()),
            ("sanitizer keys", [self.cache(508, sanitizer, 2, digest="30"), self.cache(509, sanitizer, 1, digest="31")],
             set()),
            ("sanitizer runs", [dict(self.cache(identifier, sanitizer, age), key=f"{sanitizer}{identifier}")
                               for identifier, age in ((510, 2), (511, 1))], {510}),
            ("Mac toolchains", [self.cache(512, mac, 2), self.cache(513, mac, 1, digest="b" * 64)], {512}),
            ("no replacement on main", [self.cache(512, mac, 2), self.cache(513, mac, 1, ref=OWN)], set()),
        ):
            with self.subTest(case):
                unrelated = [dict(entry, key=f"unrelated-{index}", id=1000 + index)
                             for index, entry in enumerate(self.entries * 6)]
                complete = self.entries + unrelated + entries
                self.list_caches(complete[:100], complete[100:])
                calls, deleted = self.report(run="")
                self.assertEqual(self.OLDER | expected, deleted)
                self.assertEqual([], self.opened(calls))

    def test_an_older_download_goes_only_after_a_job_has_restored_the_new_one(self):
        nuget, linux, arm, windows = (policy.DOWNLOAD_CACHE_PREFIXES[index] for index in (0, 1, 2, 4))
        self.assertEqual(("nuget-Windows-", "native-build-tool-archives-linux-x64-", "native-build-tool-archives-win-x64-"),
                         (nuget, linux, windows))
        new = "b" * 64
        for case, entries, expected in (
            ("the new copy is there and was restored",
             [self.download(601, nuget, 3), self.download(602, nuget, 2), self.download(603, nuget, 1, digest=new),
              self.download(604, windows, 2), self.download(605, windows, 1, digest=new)], {601, 602, 604}),
            ("no new copy", [self.download(601, nuget, 2)], set()),
            ("no job has restored the new copy",
             [self.download(601, nuget, 2), self.download(602, nuget, 1, digest=new, restored=False)], set()),
            ("only the copy in the middle was restored",
             [self.download(601, nuget, 3, restored=False), self.download(602, nuget, 2),
              self.download(603, nuget, 1, digest=new, restored=False)], {601}),
            ("the new copy belongs to another ref",
             [self.download(601, nuget, 2), self.download(602, nuget, 1, digest=new, ref=OWN)], set()),
            ("two listed kinds with a common beginning",
             [self.download(601, linux, 2), self.download(602, arm, 1, digest=new)], set()),
            ("a kind that is not listed begins like one that is",
             [self.download(601, nuget, 2), self.download(602, nuget + "ARM64-", 1, digest=new),
              self.download(603, nuget + "ARM64-", 3)], set()),
            ("a key that only begins like a download", [self.download(601, nuget, 2, digest="a" * 65),
                                                       self.download(602, nuget, 1)], set()),
            ("the same key twice", [self.download(601, nuget, 2), self.download(602, nuget, 1)], {601}),
            ("the same key for other paths", [self.download(601, nuget, 2), self.download(602, nuget, 1, version="2")], set()),
        ):
            with self.subTest(case):
                self.list_caches(self.entries + entries)
                calls, deleted = self.report(run="")
                self.assertEqual(self.OLDER | expected, deleted)
                self.assertEqual([], self.opened(calls))

    def test_a_difference_deletes_the_platform_and_opens_the_switch(self):
        self.finding()
        self.finding("linux-arm64", status="equal")
        library = dict(head_branch="main", event="workflow_dispatch", display_title=policy.RUN_TITLE,
                       status="completed", head_repository=dict(full_name="APKiwiOrg/KhaozEngine"))
        self.answer(policy.LIBRARY_RUNS, {"workflow_runs": [
            dict(library, id=870, head_sha=self.head, status="queued"),
            dict(library, id=850, head_sha=self.head), dict(library, id=800, head_sha=self.good)]})
        # A job that has not started lists no steps.
        self.answer("actions/runs/870/jobs?per_page=100", {"jobs": [dict(name=f"Test: native-object-bytes-{RID}")]})
        for run, conclusion in ((850, "skipped"), (800, "success")):
            self.answer(f"actions/runs/{run}/jobs?per_page=100", {"jobs": [
                dict(name=f"Test: native-object-bytes-{RID}",
                     steps=[dict(name="Record a byte-equal library", conclusion=conclusion)])]})
        calls, deleted = self.report()
        self.assertEqual(self.OLDER | {1, 11}, deleted)
        issue, = self.opened(calls)
        self.assertEqual(["issue", "create"], issue[:2])
        labels = [issue[index + 1] for index, argument in enumerate(issue) if argument == "--label"]
        self.assertIn("native-object-cache-off", labels)
        self.assertIn("confidence/verified", labels)
        self.assertEqual({RID}, policy.switched_off([{"title": issue[issue.index("--title") + 1]}]))
        body = issue[-1]
        for expected in (library_path(RID), "#12", "#13", self.head[:10], "actions/runs/7", "actions/runs/900"):
            self.assertIn(expected, body)
        # A branch name of a landing is text from outside, and the issue carries none of it.
        self.assertNotIn("@everyone", body)

    def test_a_difference_keeps_what_a_later_library_run_saved(self):
        self.finding()
        for ended, kept in (("2026-12-30T07:30:00Z", {2, 12}), ("2026-12-30T08:00:00.5Z", set())):
            with self.subTest(ended=ended):
                self.assertEqual(self.OLDER - kept, self.report(ended=ended)[1])

    def test_a_delete_failure_does_not_block_any_other_cache_deletion(self):
        self.finding("linux-arm64")
        mac = policy.cache_prefix("build", policy.MAC_RID)
        older, newest = self.cache(201, mac, 2), self.cache(202, mac, 1)
        shader = [self.cache(number, "shader-stages-v1-Linux-X64-", age) for number, age in ((203, 2), (204, 1))]
        self.list_caches([*self.entries, older, newest, *shader])
        for status, code in ((404, 0), (403, 1), (0, 1)):
            with self.subTest(status=status):
                self.answer("actions/caches/201", status)
                _, deleted = self.report(code=code)
                self.assertEqual(self.OLDER | {101, 111, 201, 203}, deleted)

        self.list_caches([*self.entries, dict(older, created_at="invalid"), newest, *shader])
        self.assertEqual(self.OLDER | {101, 111, 203}, self.report(code=1)[1])

    def test_the_daily_sanitizer_purge_needs_no_checkout_and_takes_only_its_family_on_main(self):
        path = SCRIPTS.parent / ".github/workflows/native-sanitizer-cache.yml"
        workflow = Document(path.name, path.read_text(encoding="utf-8")).read()
        purge, = [item["run"] for item in workflow["jobs"]["objects"]["steps"] if "DELETE" in item.get("run", "")]
        prefix = policy.SANITIZER_CACHE_PREFIX
        listed = [dict(self.cache(number, prefix, 1), key=f"{prefix}{name}")
                  for number, name in ((501, "501"), (502, "502"), (503, "503"), (504, "extra-504"))]
        self.answer(f"{self.CACHES}&key={prefix}&per_page=100", [dict(total_count=4, actions_caches=listed)])
        empty = self.temp / "failed-checkout"
        empty.mkdir()
        for status, code in ((204, 0), (404, 1)):
            with self.subTest(status=status):
                self.answer("actions/caches/501", status)
                (self.host / "calls").unlink(missing_ok=True)
                result = subprocess.run(
                    ["bash", "-e", "-c", purge], cwd=empty, capture_output=True, text=True, timeout=60,
                    env={**os.environ, "PATH": f"{self.temp / 'bin'}{os.pathsep}{os.environ['PATH']}",
                         "FIXTURE_HOST": str(self.host), "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine", **workflow["env"]})
                self.assertEqual(code, result.returncode, result.stdout + result.stderr)
                self.assertEqual({501, 502, 503}, self.calls()[1])

    def test_a_mac_object_difference_deletes_its_cache_and_opens_the_switch(self):
        rid = policy.MAC_RID
        self.finding(rid, differences=[f"objects/{rid}/CMakeFiles/Jolt.dir/body.cpp.o"])
        self.answer(policy.LIBRARY_RUNS, {"workflow_runs": []})
        key = policy.cache_prefix("build", rid)
        self.list_caches([*self.entries, self.cache(201, key, 2), self.cache(202, key, 1), self.cache(203, key, 0),
                          self.cache(204, key, 3, ref=OWN), self.cache(205, key + "extra-", 3)])
        calls, deleted = self.report(ended="2026-12-30T08:00:00.5Z")
        self.assertEqual(self.OLDER | {201}, deleted)
        issue, = self.opened(calls)
        self.assertEqual({rid}, policy.switched_off([{"title": issue[issue.index("--title") + 1]}]))

    def test_a_difference_is_reported_once(self):
        self.finding()
        issues = "issues?labels=native-object-cache-off&state=all&per_page=100"
        self.list_caches([])
        body = self.opened(self.report()[0])[0][-1]
        for case, issue, comments, expected in (
            ("a closed one of another run", {"state": "closed"}, [], "create"),
            ("an open one of another run", {"state": "open"}, [], "comment"),
            ("an open one of another platform", {"state": "open", "title": "linux-arm64 differs"}, [], "create"),
            ("an open one of this run", {"state": "open", "body": body}, [], None),
            ("a closed one of this run", {"state": "closed", "body": body}, [], None),
            ("a comment of this run", {"state": "open"}, [{"body": "Looking"}, {"body": body}], None),
        ):
            with self.subTest(case):
                self.answer(issues, [{"number": 31, "title": "linux-x64 differs", "body": None, **issue}])
                self.answer("issues/31/comments?per_page=100", comments)
                self.assertEqual([expected] if expected else [], [call[1] for call in self.opened(self.report()[0])])

    def test_a_job_that_github_let_down_is_not_done(self):
        self.answer(self.CACHES, None)
        self.assertEqual(set(), self.report(code=1, run="")[1])
        self.assertEqual(set(), self.report(code=1)[1])

    def test_inconsistent_listings_only_fail_when_a_purge_is_due(self):
        count = len(self.entries)
        for case, pages in (
            ("truncated", [dict(total_count=count + 1, actions_caches=self.entries)]),
            ("counts changed", [dict(total_count=count, actions_caches=self.entries[:8]),
                                dict(total_count=count + 1, actions_caches=self.entries[8:])]),
            ("duplicate across pages", [dict(total_count=count + 1, actions_caches=entries)
                                        for entries in (self.entries, self.entries[:1])]),
        ):
            with self.subTest(case):
                shutil.rmtree(self.findings)
                self.findings.mkdir()
                self.answer(self.CACHES, pages)
                self.assertEqual(set(), self.report(run="")[1])
                self.assertEqual(set(), self.report()[1])
                self.finding()
                self.assertEqual(set(), self.report(code=1)[1])

    def test_a_finding_that_is_not_what_the_check_writes_is_refused(self):
        for case, changes in (
            ("another commit", {"commit": "0" * 40}),
            ("another platform", {"rid": "linux-arm64"}),
            ("a path outside the platform", {"differences": ["lib/linux-x64/../../x"]}),
            ("markup as a path", {"differences": ["lib/linux-x64/`@everyone`"]}),
            ("a difference without files", {"differences": []}),
            ("an extra field", {"note": "run this"}),
            ("a run that is no number", {"partner": {"run": "7; x", "attempt": 1, "commit": "0" * 40,
                                                     "reused_objects": 1}}),
        ):
            with self.subTest(case):
                self.finding(**changes)
                calls, deleted = self.report(code=1, done=True)
                self.assertEqual([], self.opened(calls))
                self.assertEqual(self.OLDER, deleted)


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(case)
                      for case in (SwitchTests, TakeOverTests, ReportTests))


if __name__ == "__main__":
    unittest.main()
