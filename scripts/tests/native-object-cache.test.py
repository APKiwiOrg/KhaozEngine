#!/usr/bin/env python3
"""Exercise what Product CI reuses, takes over and reports of the native builds against a fake GitHub."""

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
        """Dispatch runs of main, each with the conclusion of its byte check jobs, newest last."""
        listed = []
        for number, (conclusion, checks, *changes) in enumerate(runs):
            run = dict(id=900 + number, run_attempt=1, head_sha=self.commit, head_branch="main",
                       event="workflow_dispatch", status="completed" if conclusion else "in_progress",
                       conclusion=conclusion, display_title=policy.CLEAN_TITLE,
                       head_repository=dict(full_name="APKiwiOrg/KhaozEngine"))
            run.update(*changes)
            attempt = run["run_attempt"]
            jobs = [dict(id=run["id"] * 10 + index, run_id=run["id"], run_attempt=attempt, head_sha=self.commit,
                         name=f"Test: native-object-bytes-{rid}", conclusion="success" if check == "no-partner" else check,
                         steps=[dict(name=policy.NO_PARTNER_STEP, conclusion="success")] if check == "no-partner" else [])
                    for index, (rid, check) in enumerate(zip(policy.COMPARED_RIDS, checks))]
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

    def test_a_night_skips_only_native_inputs_that_the_mac_compiled(self):
        self.publish_library_runs(("success", ("success", "success", "no-partner")))
        listing = self.host / "actions_runs_900_attempts_1_jobs?per_page=100"
        data = json.loads(listing.read_text())
        for conclusion, expected in (("skipped", "true"), ("success", "false")):
            with self.subTest(conclusion=conclusion):
                build = dict(data["jobs"][0], id=50, name=f"Build: native-{policy.MAC_RID}", conclusion="success",
                             steps=[dict(name="Build and test macOS", conclusion=conclusion)])
                listing.write_text(json.dumps(dict(total_count=4, jobs=[*data["jobs"], build])))
                self.assertEqual(expected, self.run_script("mac-night")["build"])
        self.another_tree()
        self.assertEqual("false", self.run_script("mac-night")["build"])
        (self.repo / "native/input.txt").write_text("New source")
        self.git("add", "native/input.txt")
        self.git("commit", "-qm", "Change native")
        self.assertEqual("true", self.run_script("mac-night")["build"])

    def test_mac_lookup_does_not_read_the_older_linux_only_library_jobs(self):
        self.publish_library_runs(("success", ("success", "success"), {"display_title": policy.RUN_TITLE}),
                                  ("success", ("success", "success", "no-partner")))
        (self.host / "actions_runs_900_attempts_1_jobs?per_page=100").unlink()
        self.run_script("mac-night", "--report")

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
        object_path = "a/b/testR"
        archive_name = f"native-objects-build-{policy.MAC_RID}"
        for fault in ("none", "fork", "other tree", "wrong receipt", "changed archive", "advanced main", "upload failed"):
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
if args[:1] == ['api'] and '-X' not in args:
    name = args[-1].removeprefix('repos/APKiwiOrg/KhaozEngine/').split('&sort')[0].replace('/', '_')
    print((host / name).read_text() if (host / name).exists() else json.dumps([]) if name.startswith('issues') else
          json.dumps(dict(actions_caches=[], workflow_runs=[], jobs=[])))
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
        for job in ("build", "worlddata"):
            for offset, rid in enumerate(LINUX):
                start = 100 * offset + (10 if job == "worlddata" else 0)
                entries = [dict(id=start + age, key=f"native-objects-v1-{job}-{rid}-hash-{age}", created_at=f"2026-12-30T{10 - age:02}:00:00.5Z")
                           for age in (1, 2, 3, 4)]
                self.answer(f"actions/caches?key=native-objects-v1-{job}-{rid}-&ref=refs/heads/main",
                            {"actions_caches": entries})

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

    def report(self, code=0, ended="2026-12-30T09:30:00Z", done=None, promoted=None):
        output = self.temp / "output"
        output.write_text("")
        (self.host / "calls").unlink(missing_ok=True)
        result = subprocess.run(
            [sys.executable, "-B", str(SCRIPTS / "native-object-report.py"),
             *(["--promoted-mac", promoted] if promoted else [str(self.findings)])], cwd=self.temp,
            env={**os.environ, "PATH": f"{self.temp / 'bin'}{os.pathsep}{os.environ['PATH']}",
                 "FIXTURE_HOST": str(self.host), "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine",
                 "LIBRARY_RUN_ID": "900", "LIBRARY_HEAD_SHA": self.head, "LIBRARY_ENDED": ended,
                 "GITHUB_OUTPUT": str(output), "PYTHONDONTWRITEBYTECODE": "1"},
            capture_output=True, text=True, timeout=60)
        self.assertEqual(code, result.returncode, result.stdout + result.stderr)
        self.assertEqual("done=true\n" if not promoted and (code == 0 or done) else "", output.read_text())
        calls = [json.loads(line) for line in (self.host / "calls").read_text().splitlines()]
        deleted = {int(call[-1].rpartition("/")[2]) for call in calls if "DELETE" in call}
        return calls, deleted

    def opened(self, calls):
        return [call for call in calls if call[:2] in (["issue", "create"], ["issue", "comment"])]

    def test_only_a_listed_new_mac_generation_replaces_older_main_entries(self):
        prefix = policy.cache_prefix("build", policy.MAC_RID)
        keys = [f"{prefix}{'a' * 64}-{number}" for number in range(1, 5)]
        entries = [dict(id=number, key=key, created_at=f"2026-12-30T0{number}:00:00Z",
                        ref="refs/heads/main" if number < 3 else "refs/pull/7/merge")
                   for number, key in enumerate(keys[:3], 1)]
        endpoint = f"actions/caches?key={prefix}&ref=refs/heads/main&per_page=100"
        for promoted, total, deleted in ((keys[1], 3, {1}), (keys[3], 3, set()), (keys[1], 4, set())):
            with self.subTest(promoted=promoted, total=total):
                self.answer(endpoint, [{"total_count": total, "actions_caches": entries[::-1]}])
                self.assertEqual(deleted, self.report(promoted=promoted, code=int(not deleted))[1])

    def test_without_a_difference_the_two_newest_entries_of_each_prefix_stay(self):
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
                self.assertEqual({3, 4, 13, 14, 103, 104, 113, 114}, deleted)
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
        self.assertEqual({1, 2, 3, 4, 11, 12, 13, 14, 103, 104, 113, 114}, deleted)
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
        self.assertEqual({3, 4, 13, 14, 103, 104, 113, 114}, self.report(ended="2026-12-30T07:30:00Z")[1])

    def test_a_mac_object_difference_deletes_its_cache_and_opens_the_switch(self):
        rid = policy.MAC_RID
        self.finding(rid, differences=[f"objects/{rid}/CMakeFiles/Jolt.dir/body.cpp.o"])
        self.answer(policy.LIBRARY_RUNS, {"workflow_runs": []})
        key = policy.cache_prefix("build", rid)
        self.answer(f"actions/caches?key={key}&ref=refs/heads/main", {"actions_caches": [
            dict(id=201, key=key + "sdk-old", created_at="2026-12-30T08:00:00Z"),
            dict(id=202, key=key + "sdk-next", created_at="2026-12-30T10:00:00Z")]})
        calls, deleted = self.report()
        self.assertEqual({3, 4, 13, 14, 103, 104, 113, 114, 201}, deleted)
        issue, = self.opened(calls)
        self.assertEqual({rid}, policy.switched_off([{"title": issue[issue.index("--title") + 1]}]))

    def test_a_difference_is_reported_once(self):
        self.finding()
        issues = "issues?labels=native-object-cache-off&state=all&per_page=100"
        for job in policy.CACHE_JOBS:
            for rid in LINUX:
                self.answer(f"actions/caches?key={policy.cache_prefix(job, rid)}&ref=refs/heads/main", {"actions_caches": []})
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
        self.answer("actions/caches?key=native-objects-v1-build-linux-x64-&ref=refs/heads/main", {"message": "Bad gateway"})
        self.assertEqual({103, 104, 113, 114, 13, 14}, self.report(code=1)[1])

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
                self.assertEqual({3, 4, 13, 14, 103, 104, 113, 114}, deleted)


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(case)
                      for case in (SwitchTests, TakeOverTests, ReportTests))


if __name__ == "__main__":
    unittest.main()
