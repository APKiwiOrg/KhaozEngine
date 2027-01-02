#!/usr/bin/env python3
"""Exercise the byte check of a library run against owned stages and a fake GitHub."""

import json
import shutil
import unittest

from side_by_side import SideBySide
from native_object_fixture import MAC_NOTICE_INPUTS, RID, TODAY, Fixture
from native_object_policy import FILL_RECORD, LINUX_RIDS, MAC_RID, STORE_JOBS, WINDOWS_RID, store_key
from native_stage import library_path, read_inventory, symbol_path, write_inventory

MAC_OBJECT = "src/physics/CMakeFiles/Jolt.dir/body.cpp.o"


def mac_evidence(stage, digest, sdk, object_name=MAC_OBJECT):
    entry = read_inventory(stage)[MAC_RID]
    return {"qualified-build.json": json.dumps(dict(rid=MAC_RID, source=entry["source"],
            reused_objects=entry["reused_objects"], notice_inputs=MAC_NOTICE_INPUTS, mac_toolchain=dict(digest=sdk * 64,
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

    def compare(self, fresh=None, *, code=0, rid=RID, reused=None, objects=({501: False}, {502: False}), **environment):
        """Run the check. Its count of reused objects is that of the partner unless the case names another."""
        finding = self.temp / "finding" / f"{rid}.json"
        for head in self.git("rev-list", "--all", "HEAD").split():
            finished = [{"id": run["databaseId"], "event": run["event"], "run_attempt": 1, "conclusion": "success",
                         "created_at": TODAY}
                        for run in self.runs if run["headSha"] == head]
            path = f"actions_workflows_product-ci.yml_runs?head_sha={head}&per_page=100"
            (self.host / path).write_text(json.dumps(
                {"workflow_runs": finished + [run for run in self.reruns if run["head_sha"] == head]}))
        if any(objects):
            self.list_objects(rid, *objects)
        part = self.part(fresh, rid) if fresh else self.fresh_part(rid)
        args = []
        if rid == MAC_RID:
            results = self.temp / "fresh-results"
            results.mkdir(exist_ok=True)
            for name, contents in mac_evidence(part, "a", "1").items():
                (results / name).write_text(contents)
            args = ["--results", str(results)]
        outputs = self.run_script("compare", "--rid", rid, "--stage", str(part), "--finding", str(finding),
                                  "--objects-hash", "d" * 64, *args, code=code,
                                  **{"GITHUB_REF": "refs/heads/main", "GITHUB_RUN_ID": "77", **environment})
        if not finding.exists():
            return None
        record = json.loads(finding.read_text())
        self.assertEqual(record["status"], outputs["status"])
        if reused is None:
            reused = record["partner"]["reused_objects"] if record["partner"] else 0
        self.assertEqual(str(reused), outputs["reused"])
        self.assertEqual((rid, self.commit), (record["rid"], record["commit"]))
        # Objects are only saved behind a green check, and only those of main. The finding stands for the newest artifacts.
        newest = [[number for number, expired in listed.items() if not expired][-1:] for listed in objects]
        numbered = rid in LINUX_RIDS and record["status"] in ("equal", "no-partner") and all(newest)
        self.assertEqual(dict(zip(STORE_JOBS, sum(newest, []))) if numbered else None, record["artifacts"])
        saved = numbered and "GITHUB_REF" not in environment
        self.assertEqual(store_key(rid, "d" * 64, 77) if saved else None, record["key"])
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
        for environment in ({}, {"GITHUB_REF": "refs/heads/feature/x"}):
            with self.subTest(environment):
                finding = self.compare(**environment)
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
                archive = self.publish_upload(42, job_id, f"native-results-{MAC_RID}",
                                              mac_evidence(partner, digest, sdk, object_name), keep_results=True)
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

    def test_a_finding_stands_for_the_artifacts_that_github_lists_when_it_is_written(self):
        for case, objects in (
            ("GitHub does not answer", ({}, {})),
            ("a rerun of the jobs", ({501: False, 511: False}, {502: True, 512: False})),
            ("one has expired", ({501: False}, {502: True})),
            ("one was never there", ({}, {502: False})),
        ):
            with self.subTest(case):
                self.assertEqual("no-partner", self.compare(objects=objects)["status"])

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

    def test_a_branch_without_a_landing_reads_no_other_run(self):
        other = self.publish_pull_request(self.stage("other", changed=[library_path(RID)]), run_id=40, day=2)
        for how in (None, "log answers 404"):
            with self.subTest(how):
                if how:
                    self.spoil(other, how)
                finding = self.compare(GITHUB_REF="refs/heads/feature/x")
                self.assertEqual(("no-partner", None), (finding["status"], finding["partner"]))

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


class CompareWindowsTests(Fixture):
    TOOLS, OTHER = "a" * 64, "b" * 64
    OBJECT = "src/CMakeFiles/core.dir/ground.cpp.obj"

    def object_of_cl(self, code, time):
        path = f"D:\\a\\KhaozEngine\\KhaozEngine\\native\\out\\build\\windows-x64\\{self.OBJECT}".replace("/", "\\")
        return b"\x64\x86\1\0" + time.to_bytes(4, "little") + b"\x01\x11\0\0\0\0" + path.encode() + b"\0" + code

    def compare(self, build, worlddata, stored=None, *, fills=({}, {}), listed=None, code=0, ref="refs/heads/main",
                artifacts=("501", "502")):
        """Each store maps a key to the code of its object. The ccache here unpacks what is kept as it is."""
        ccache, work = self.temp / "ccache", self.temp / "windows"
        ccache.write_text('#!/bin/sh\ncp "$2" ccache-result.o; ! grep -q broken "$2"\n')
        ccache.chmod(0o755)
        shutil.rmtree(work, ignore_errors=True)
        for job, changes in zip(("build", "worlddata"), fills):
            (work / "fills" / job).mkdir(parents=True)
            if changes is not None:
                (work / "fills" / job / FILL_RECORD).write_text(
                    json.dumps({"tools": self.TOOLS, "failed": [], "error": "", **changes}))
        for time, (name, store) in enumerate((("fresh/build", build), ("fresh/worlddata", worlddata), ("stored", stored or {}))):
            for key, contents in store.items():
                entry = work / name / key / (key * 39)
                entry.parent.mkdir(parents=True)
                entry.write_bytes(self.object_of_cl(contents, time))
        prefix = store_key(WINDOWS_RID, self.TOOLS, "")
        (self.host / f"actions_caches?key={prefix}&ref=refs_heads_main").write_text(
            json.dumps({"total_count": int(stored is not None if listed is None else listed)}))
        finding = work / "finding.json"
        outputs = self.run_script(
            "compare-windows", "--fills", str(work / "fills"), "--objects", str(work / "fresh"), "--artifacts",
            *artifacts, "--stored", str(work / "stored"),
            "--restored", f"{prefix}41" if stored else "", "--ccache", str(ccache), "--finding", str(finding), code=code,
            GITHUB_REF=ref, GITHUB_RUN_ID="77")
        record = json.loads(finding.read_text())
        self.assertEqual((record["status"], WINDOWS_RID, self.commit), (outputs["status"], record["rid"], record["commit"]))
        saved = record["partner"] is not None and record["status"] in ("equal", "no-partner") and ref == "refs/heads/main"
        self.assertEqual(f"{prefix}77" if saved else None, record["key"])
        self.assertEqual({"build": 501, "worlddata": 502} if record["partner"] else None, record["artifacts"])
        return record["status"], record["differences"], record["partner"]

    def test_it_compares_both_jobs_with_each_other_and_with_the_stored_copy(self):
        name = f"objects/win-x64/{self.OBJECT}"
        for case, stores, options, expected in (
            ("the first landing", ({"a": b"1"}, {"a": b"1"}), {}, ("no-partner", [], (None, 0, 1))),
            ("all are equal", ({"a": b"1", "b": b"2"}, {"a": b"1"}, {"a": b"1", "b": b"2"}), {}, ("equal", [], (41, 2, 1))),
            ("on a branch", ({"a": b"1"}, {"a": b"1"}, {"a": b"1"}), {"ref": "refs/heads/feature/x"}, ("equal", [], (41, 1, 1))),
            ("an old object is stored", ({"a": b"1"}, {"b": b"1"}, {"a": b"0"}), {"code": 1}, ("different", [name], (41, 1, 0))),
            ("the jobs differ", ({"a": b"1"}, {"a": b"0"}), {"code": 1}, ("different", [name], (None, 0, 1))),
            ("a new option of every object", ({"a": b"1"}, {"a": b"1"}, {"b": b"0"}), {}, ("no-partner", [], (41, 0, 1))),
        ):
            with self.subTest(case):
                status, differences, partner = self.compare(*stores, **options)
                self.assertEqual(expected, (status, differences, tuple(partner.values())))

    def test_what_says_nothing_about_the_objects_keeps_nothing(self):
        one = {"a": b"1"}
        planted = {"failed": ["A comment in a header"]}
        for case, stores, options, status, differences in (
            ("a planted case failed", (one, {}), {"fills": ({}, planted), "code": 1}, "different", ["planted/A comment in a header"]),
            ("other tools", (one, one), {"fills": ({}, {"tools": self.OTHER})}, "no-partner", []),
            ("one job could use no ccache", (one, {}), {"fills": ({}, {"tools": ""})}, "no-partner", []),
            ("neither could", ({}, {}), {"fills": ({"tools": ""}, {"tools": ""})}, "no-partner", []),
            ("the planted cases could not run", (one, {}), {"fills": ({}, {"error": "x"}), "code": 1}, "unreadable", []),
            ("a job left no record", (one, one), {"fills": ({}, None), "code": 1}, "unreadable", []),
            ("a stored copy that was not restored", (one, one), {"listed": True, "code": 1}, "unreadable", []),
            ("an entry that cannot be unpacked", (one, {"a": b"broken"}), {"code": 1}, "unreadable", []),
            ("no common key", (one, {"b": b"1"}), {"code": 1}, "unreadable", []),
            ("a job without objects", (one, {}), {"code": 1}, "unreadable", []),
            ("artifacts without a number", (one, one), {"artifacts": ("", ""), "code": 1}, "unreadable", []),
        ):
            with self.subTest(case):
                self.assertEqual((status, differences, None), self.compare(*stores, **options))

    def test_the_objects_are_fetched_only_where_both_jobs_filled_with_the_same_tools(self):
        self.list_objects(WINDOWS_RID, {501: False, 511: False}, {512: False})
        for case, fills, expected in (
            ("both filled", ({}, {}), self.TOOLS), ("other tools", ({}, {"tools": self.OTHER}), ""),
            ("no ccache", ({"tools": ""}, {"tools": ""}), ""), ("a planted case failed", ({"failed": ["A case"]}, {}), ""),
            ("the cases could not run", ({}, {"error": "x"}), ""),
        ):
            with self.subTest(case):
                folder = self.temp / "fills"
                for job, changes in zip(("build", "worlddata"), fills):
                    (folder / job).mkdir(parents=True, exist_ok=True)
                    (folder / job / FILL_RECORD).write_text(json.dumps({"tools": self.TOOLS, "failed": [], "error": "", **changes}))
                # The comparison speaks for the artifacts that were fetched, so their numbers come before the downloads.
                numbers = {"build": "511", "worlddata": "512"} if expected else {}
                self.assertEqual({**numbers, "tools": expected}, self.run_script("windows-tools", str(folder), GITHUB_RUN_ID="77"))
        for job in STORE_JOBS:
            (folder / job / FILL_RECORD).write_text(json.dumps({"tools": self.TOOLS, "failed": [], "error": ""}))
        self.list_objects(WINDOWS_RID, {501: False}, {502: True})
        self.assertEqual({}, self.run_script("windows-tools", str(folder), code=1, GITHUB_RUN_ID="77"))


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(case) for case in (CompareTests, CompareWindowsTests))


if __name__ == "__main__":
    unittest.main()
