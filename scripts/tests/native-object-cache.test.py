#!/usr/bin/env python3
"""Exercise what Product CI reuses and takes over of the native builds against a fake GitHub."""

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


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(case)
                      for case in (SwitchTests, TakeOverTests))


if __name__ == "__main__":
    unittest.main()
