#!/usr/bin/env python3
"""Exercise the byte check of a library run against owned stages and a fake GitHub."""

import json
import unittest
from zipfile import ZipFile

from side_by_side import SideBySide
from native_object_fixture import RID, TODAY, Fixture
from native_object_policy import MAC_RID
from native_stage import library_path, read_inventory, sha256, symbol_path, write_inventory

MAC_OBJECT = "src/physics/CMakeFiles/Jolt.dir/body.cpp.o"


def mac_evidence(stage, digest, sdk, object_name=MAC_OBJECT):
    entry = read_inventory(stage)[MAC_RID]
    return {"qualified-build.json": json.dumps(dict(rid=MAC_RID, source=entry["source"],
            reused_objects=entry["reused_objects"], mac_toolchain=dict(digest=sdk * 64,
            compiler="Apple clang fixture", sdk=f"MacOSX ({sdk})"))),
            "shipping-objects.txt": f"{digest * 64}  {object_name}\n"}


class CompareTests(Fixture):
    def setUp(self):
        """The native inputs land as on main, by a merge commit whose second parent is the head of the pull request."""
        super().setUp()
        self.fresh = {}
        base = self.commit
        self.git("switch", "-q", "--detach")
        (self.repo / "native/input.txt").write_text("landed")
        self.git("add", "native/input.txt")
        self.git("commit", "-qm", "Change native")
        self.head = self.git("rev-parse", "HEAD")
        self.git("switch", "-q", "--detach", base)
        self.git("merge", "-q", "--no-ff", "-m", "Merge pull request", self.head)
        self.commit = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/origin/main", self.commit)

    def fresh_part(self, rid):
        """The part that a library run builds from nothing at this commit."""
        if (self.commit, rid) not in self.fresh:
            self.fresh[self.commit, rid] = self.part(self.stage(f"fresh-{len(self.fresh)}"), rid)
        return self.fresh[self.commit, rid]

    def compare(self, fresh=None, *, code=0, rid=RID, reused=None, **environment):
        """Run the check. Its count of reused objects is that of the partner unless the case names another."""
        finding = self.temp / "finding" / f"{rid}.json"
        for head in self.git("rev-list", "--all", "HEAD").split():
            finished = [{"id": run["databaseId"], "event": run["event"], "run_attempt": 1, "conclusion": "success",
                         "created_at": TODAY}
                        for run in self.runs if run["headSha"] == head]
            path = f"actions_workflows_product-ci.yml_runs?head_sha={head}&per_page=100"
            (self.host / path).write_text(json.dumps(
                {"workflow_runs": finished + [run for run in self.reruns if run["head_sha"] == head]}))
        part = self.part(fresh, rid) if fresh else self.fresh_part(rid)
        args = []
        if rid == MAC_RID:
            results = self.temp / "fresh-results"
            results.mkdir(exist_ok=True)
            for name, contents in mac_evidence(part, "a", "1").items():
                (results / name).write_text(contents)
            args = ["--results", str(results)]
        outputs = self.run_script("compare", "--rid", rid, "--stage", str(part), "--finding", str(finding), *args, code=code,
                                  **environment)
        if not finding.exists():
            return None
        record = json.loads(finding.read_text())
        self.assertEqual(record["status"], outputs["status"])
        if reused is None:
            reused = record["partner"]["reused_objects"] if record["partner"] else 0
        self.assertEqual(str(reused), outputs["reused"])
        self.assertEqual((rid, self.commit), (record["rid"], record["commit"]))
        return record

    def test_a_differing_byte_is_red_and_names_the_file(self):
        partner = self.stage("partner", reused=7)
        self.publish(partner, run_id=42)
        for name, path in (("library", library_path(RID)), ("symbols", symbol_path(RID))):
            with self.subTest(name):
                finding = self.compare(self.stage(f"fresh-{name}", changed=[path]), code=1)
                self.assertEqual(("different", [path]), (finding["status"], finding["differences"]))
                self.assertEqual((42, 7), (finding["partner"]["run"], finding["partner"]["reused_objects"]))

    def test_equal_bytes_are_green(self):
        self.publish_pull_request(self.stage("partner", reused=7), run_id=42, head=self.head)
        finding = self.compare()
        self.assertEqual(("equal", []), (finding["status"], finding["differences"]))

    def test_mac_compares_shipping_objects_from_the_logged_upload(self):
        for digest, sdk, object_name, corrupt, expected in (
            ("a", "1", MAC_OBJECT, False, "equal"),
            ("b", "1", MAC_OBJECT, False, "different"),
            ("b", "2", MAC_OBJECT, False, "no-partner"),
            ("a", "1", "../body.cpp.o", False, "unreadable"),
            ("a", "1", MAC_OBJECT, True, "unreadable"),
        ):
            with self.subTest(expected=expected, corrupt=corrupt):
                self.withdraw_runs()
                partner = self.stage(f"partner-{digest}-{sdk}-{expected}-{corrupt}", changed=[library_path(MAC_RID)])
                entries = read_inventory(partner)
                entries[MAC_RID]["reused_objects"] = 5
                write_inventory(partner, entries)
                job_name = f"Build: native-{MAC_RID}"
                job_id = self.publish(partner, run_id=42)[job_name]
                listing = self.host / "actions_runs_42_attempts_1_jobs?per_page=100"
                recorded = json.loads(listing.read_text())
                job = next(row for row in recorded["jobs"] if row["id"] == job_id)
                artifact_id = job_id + 200
                archive = self.host / f"actions_artifacts_{artifact_id}_zip"
                with ZipFile(archive, "w") as bundle:
                    for name, contents in mac_evidence(partner, digest, sdk, object_name).items():
                        bundle.writestr(name, contents)
                upload = job["steps"][-1]
                name = f"native-results-{MAC_RID}"
                job["steps"].append(dict(upload, number=upload["number"] + 1, name=f"Keep test results: {name}"))
                listing.write_text(json.dumps(recorded))
                (self.host / f"actions_jobs_{job_id}").write_text(json.dumps(job))
                rows = [f"##[group]{upload['name']}", f"  name: {name}", "##[endgroup]",
                        f"SHA256 digest of uploaded artifact is {sha256(archive)}",
                        f"Artifact {name} has been successfully uploaded! Final size is {archive.stat().st_size} bytes. "
                        f"Artifact ID is {artifact_id}"]
                with (self.host / f"actions_jobs_{job_id}_logs").open("a") as log:
                    log.writelines(f"2026-01-01T00:00:00Z {row}\n" for row in rows)
                if corrupt:
                    archive.write_bytes(archive.read_bytes() + b"x")
                code = int(expected in {"different", "unreadable"})
                finding = self.compare(rid=MAC_RID, code=code)
                self.assertEqual(expected, finding["status"])
                self.assertEqual([f"objects/{MAC_RID}/{MAC_OBJECT}"] if expected == "different" else [],
                                 finding["differences"])

    def test_a_difference_of_the_landing_stays_red_whatever_runs_later(self):
        self.publish_pull_request(self.stage("landing", reused=7, changed=[library_path(RID)]), run_id=41, day=1,
                                  head=self.head)

        def another_pull_request(run_id, day, reused):
            self.publish_pull_request(self.stage(f"other-{run_id}", reused=reused), run_id=run_id, day=day)

        def later_commit():
            self.another_tree()
            self.commit = self.git("rev-parse", "HEAD")

        for case, happen in (
            ("nothing else ran", lambda: None),
            ("a later pull request compiled everything", lambda: another_pull_request(40, 2, 0)),
            ("a later pull request reused objects", lambda: another_pull_request(39, 3, 3)),
            ("the library run is on a later commit without a native change", later_commit),
        ):
            with self.subTest(case):
                happen()
                finding = self.compare(code=1)
                self.assertEqual(("different", 41), (finding["status"], finding["partner"]["run"]))

    def test_a_library_run_is_no_partner(self):
        self.publish_pull_request(self.stage("landing"), run_id=41, day=2, head=self.head)
        # It compiled from nothing too, so it says nothing about the cache.
        self.publish(self.stage("changed", changed=[library_path(RID)]), run_id=42, event="workflow_dispatch", day=3)
        finding = self.compare()
        self.assertEqual(("equal", 41), (finding["status"], finding["partner"]["run"]))

    def test_a_run_from_a_fork_is_passed_over(self):
        self.publish_pull_request(self.stage("landing", reused=2), run_id=41, day=2, head=self.head)
        self.spoil(self.publish_pull_request(self.stage("fork", changed=[library_path(RID)]), run_id=40, day=3,
                                             head=self.head), "comes from a fork")
        finding = self.compare()
        self.assertEqual(("equal", 41), (finding["status"], finding["partner"]["run"]))

    def test_another_run_stands_in_only_where_the_landing_has_no_library(self):
        library = [library_path(RID)]
        for case, landing, changed, spoiled, expected in (
            ("equal after expiry", "artifact expired", [], None, ("equal", 40)),
            ("equal where the landing built none", "built no library", [], None, ("equal", 40)),
            ("different", "artifact expired", library, None, ("different", 40)),
            ("unreadable", "artifact expired", [], "log answers 404", ("unreadable", None)),
            ("the landing holds one that cannot be read", "log answers 404", [], None, ("unreadable", None)),
            ("the run of the landing is being rerun", "is being rerun", [], None, ("unreadable", None)),
            ("the run of the landing failed when rerun", "failed when rerun", [], None, ("unreadable", None)),
            ("its rerun passed meanwhile", "passed again after the first list", [], None, ("unreadable", None)),
        ):
            with self.subTest(case):
                self.withdraw_runs()
                self.spoil(self.publish_pull_request(self.stage(f"landing-{case}", reused=7), run_id=41, day=3,
                                                     head=self.head), landing)
                other = self.publish_pull_request(self.stage(f"other-{case}", reused=5, changed=changed), run_id=40, day=2)
                if spoiled:
                    self.spoil(other, spoiled)
                elif not changed:
                    self.publish_pull_request(self.stage(f"older-{case}", changed=library), run_id=39, day=1)
                finding = self.compare(code=0 if expected[0] == "equal" else 1, reused=0)
                partner = finding["partner"]
                self.assertEqual(expected, (finding["status"], partner and partner["run"]))

    def test_no_partner_is_green_and_says_so(self):
        for case in ("no run", "artifact expired", "built no library", "other native inputs"):
            with self.subTest(case):
                self.withdraw_runs()
                partner = self.stage(f"partner-{case}", changed=[library_path(RID)])
                if case == "other native inputs":
                    inventory = read_inventory(partner)
                    for entry in inventory.values():
                        entry["source"]["native_inputs"] = "0" * 40
                    write_inventory(partner, inventory)
                    self.publish_pull_request(partner, run_id=42, head=self.head)
                elif case != "no run":
                    self.spoil(self.publish(partner, run_id=42), case)
                finding = self.compare()
                self.assertEqual(("no-partner", None), (finding["status"], finding["partner"]))
                self.assertIn(RID, self.summary.read_text())

    def test_a_partner_that_cannot_be_read_is_red_and_no_missing_partner(self):
        for case in ("log answers 404", "log words its upload differently", "log names no checkout",
                     "artifact differs from its logged digest", "job listing is incomplete"):
            with self.subTest(case):
                self.withdraw_runs()
                self.spoil(self.publish(self.stage(f"partner-{case}", changed=[library_path(RID)]), run_id=42), case)
                finding = self.compare(code=1)
                self.assertEqual(("unreadable", None, []),
                                 (finding["status"], finding["partner"], finding["differences"]))

    def test_every_run_of_the_landing_counts(self):
        lost, library = "log answers 404", [library_path(RID)]
        for case, pull_request, merge_group, expected in (
            ("both are equal", ([], None), ([], None), ("equal", 40)),
            ("the merge group reused the pull request", ([], None), ([], "built no library"), ("equal", 40)),
            ("only the older differs", (library, None), ([], None), ("different", 40)),
            ("only the newer differs", ([], None), (library, None), ("different", 42)),
            ("the older cannot be read", ([], lost), ([], None), ("unreadable", 42)),
            ("the newer cannot be read", ([], None), ([], lost), ("unreadable", 40)),
            ("one differs beside one that cannot be read", (library, None), ([], lost), ("different", 40)),
            ("the newer is being rerun", ([], None), (library, "is being rerun"), ("unreadable", 40)),
        ):
            with self.subTest(case):
                self.withdraw_runs()
                older = self.publish_pull_request(self.stage(f"older-{case}", reused=2, changed=pull_request[0]),
                                                  run_id=40, day=1, head=self.head)
                newer = self.publish(self.stage(f"newer-{case}", reused=1, changed=merge_group[0]), run_id=42, day=2)
                for jobs, how in ((older, pull_request[1]), (newer, merge_group[1])):
                    if how:
                        self.spoil(jobs, how)
                finding = self.compare(code=0 if expected[0] == "equal" else 1)
                self.assertEqual(expected, (finding["status"], finding["partner"]["run"]))

    def test_a_rerun_that_cannot_have_held_the_landed_library_does_not_count(self):
        before = self.git("rev-parse", "HEAD^1")
        for case, run in (
            ("no attempt ever passed", dict(run=30, head=self.head, first="failure")),
            ("its artifacts have expired", dict(run=30, head=self.head, created="2026-01-01T00:00:00Z")),
            ("it tested the landing before", dict(run=30, head=before, event="merge_group")),
        ):
            with self.subTest(case):
                self.withdraw_runs()
                self.rerun(**run)
                self.assertEqual("no-partner", self.compare()["status"])

    def test_a_listing_that_fails_is_an_error_and_no_missing_partner(self):
        self.assertIsNone(self.compare(code=1, FIXTURE_LISTING_FAILS="1"))

    def test_a_build_with_reused_objects_is_no_reference(self):
        self.assertIsNone(self.compare(self.stage("fresh", reused=3), code=1))


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(CompareTests))


if __name__ == "__main__":
    unittest.main()
