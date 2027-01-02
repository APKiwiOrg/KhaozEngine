#!/usr/bin/env python3
"""Exercise what main saves, deletes and reports of its caches against a fake GitHub."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

from side_by_side import SideBySide
from native_object_fixture import RID, SCRIPTS
import native_object_policy as policy
from packed_gpu_gate_workflows import Document
from native_stage import library_path

LINUX = ["linux-x64", "linux-arm64"]
OWN = "refs/pull/7/merge"


class ReportTests(unittest.TestCase):
    """The maintenance of main after a library run, with the findings of that run as untrusted data."""

    CACHES = "actions/caches?ref=refs/heads/main"
    OLDER = {2, 3, 4, 102, 103, 104}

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
        later = host / (name + '.later')
        if later.exists():
            later.replace(host / name)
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
        self.entries = [self.cache(100 * offset + age, policy.cache_prefix(rid), age)
                        for offset, rid in enumerate(LINUX) for age in (1, 2, 3, 4)]
        self.list_caches(self.entries)

    def cache(self, identifier, prefix, age, *, digest="a" * 64, ref="refs/heads/main"):
        return dict(id=identifier, key=f"{prefix}{digest}-{identifier}", ref=ref,
                    created_at=f"2026-12-30T{10 - age:02}:00:00.5Z")

    def download(self, identifier, prefix, age, *, digest="a" * 64, ref="refs/heads/main"):
        return dict(self.cache(identifier, prefix, age, ref=ref), key=prefix + digest)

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

    def objects(self, rid):
        """The numbers of the artifacts that a library run left for this platform."""
        return {job: 500 + 10 * list(policy.STORED_RIDS).index(rid) + index for index, job in enumerate(policy.STORE_JOBS)}

    def finding(self, platform=RID, status="different", **changes):
        rid = platform
        record = {"rid": rid, "status": status, "commit": self.head,
                  "differences": [library_path(rid)] if status == "different" else [],
                  "partner": {"run": 7, "attempt": 1, "commit": self.good, "reused_objects": 40}, "key": None,
                  "artifacts": self.objects(rid) if rid in policy.STORED_RIDS else None, **changes}
        record = {name: value for name, value in record.items() if value is not ...}
        folder = self.findings / f"native-object-compare-{rid}"
        folder.mkdir(exist_ok=True)
        (folder / f"native-object-compare-{rid}.json").write_text(json.dumps(record))

    def report(self, code=0, ended="2026-12-30T09:30:00Z", done=None, run="900", stores=None, writes="true"):
        """Run the report, which is done with its run unless it failed or the case says otherwise."""
        output, summary = self.temp / "output", self.temp / "summary"
        for file in (output, summary):
            file.write_text("")
        (self.host / "calls").unlink(missing_ok=True)
        result = subprocess.run(
            [sys.executable, "-B", str(SCRIPTS / "native-object-report.py"), str(self.findings)], cwd=self.temp,
            env={**os.environ, "PATH": f"{self.temp / 'bin'}{os.pathsep}{os.environ['PATH']}",
                 "FIXTURE_HOST": str(self.host), "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine",
                 "LIBRARY_RUN_ID": run, "LIBRARY_HEAD_SHA": self.head, "LIBRARY_ENDED": ended,
                 "GITHUB_OUTPUT": str(output), "GITHUB_STEP_SUMMARY": str(summary), "CACHE_WRITES": writes,
                 "PYTHONDONTWRITEBYTECODE": "1"},
            capture_output=True, text=True, timeout=60)
        self.assertEqual(code, result.returncode, result.stdout + result.stderr)
        written = dict(line.split("=", 1) for line in output.read_text().splitlines())
        self.assertEqual(bool(run and (code == 0 if done is None else done)), written.pop("done", None) == "true")
        expected = {name: str(value) for rid, key in (stores or {}).items()
                    for name, value in ((rid, key), *((f"{rid}-{job}", number) for job, number in self.objects(rid).items()))}
        self.assertEqual(expected, written)
        return self.calls()

    def trim(self, key, code=0):
        """Delete what a copy has replaced, as the job does that saved it. The waits for the listing take no time here."""
        (self.host / "calls").write_text("")
        prompt = ("import runpy, sys, time; time.sleep = lambda seconds: None; sys.argv = sys.argv[1:]; "
                  "runpy.run_path(sys.argv[0], run_name='__main__')")
        result = subprocess.run(
            [sys.executable, "-B", "-c", prompt, str(SCRIPTS / "native_cache_copies.py"), key], capture_output=True, text=True,
            timeout=60, env={**os.environ, "PATH": f"{self.temp / 'bin'}{os.pathsep}{os.environ['PATH']}",
                             "PYTHONPATH": str(SCRIPTS), "FIXTURE_HOST": str(self.host),
                             "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine"})
        self.assertEqual(code, result.returncode, result.stdout + result.stderr)
        return self.calls()[1]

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
        native = policy.cache_prefix(RID)
        mac = policy.cache_prefix(policy.MAC_RID)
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

    def test_a_download_goes_as_soon_as_main_holds_a_newer_one(self):
        nuget, linux, arm, mac = policy.DOWNLOAD_CACHE_PREFIXES
        self.assertEqual(("nuget-Windows-v2-", "native-build-tool-archives-linux-x64-", "native-build-tool-archives-osx-arm64-"),
                         (nuget, linux, mac))
        new = "b" * 64
        for case, entries, expected in (
            ("the new copy is there",
             [self.download(603, nuget, 1, digest=new), self.download(602, nuget, 2), self.download(601, nuget, 3),
              self.download(604, mac, 2), self.download(605, mac, 1, digest=new)], {601, 602, 604}),
            ("no new copy", [self.download(601, nuget, 2)], set()),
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
        ):
            with self.subTest(case):
                self.list_caches(self.entries + entries)
                calls, deleted = self.report(run="")
                self.assertEqual(self.OLDER | expected, deleted)
                self.assertEqual([], self.opened(calls))

    def test_copies_under_an_old_name_leave_with_the_first_copy_under_the_new_one(self):
        old = [self.cache(700 + number, f"native-objects-v1-{job}-{rid}-", age) for number, (job, rid, age) in enumerate(
            (job, rid, age) for job in ("build", "worlddata") for rid in LINUX for age in (2, 1))]
        x64, arm64 = {700, 701, 704, 705}, {702, 703, 706, 707}
        x64_store, arm64_store = (self.cache(number, policy.cache_prefix(rid), 3) for number, rid in zip((1, 101), LINUX))
        nuget = [self.download(801, "nuget-Windows-", 2), self.download(802, "nuget-Windows-", 1)]
        # An old name can hold the younger copy, since a run of an older commit can end later.
        for case, entries, expected in (
            ("no new copy", [], {700, 702, 704, 706, 801}),
            ("a new copy of one platform", [x64_store], x64 | {702, 706, 801}),
            ("a new copy of both", [x64_store, arm64_store], x64 | arm64 | {801}),
            ("a new NuGet copy", [self.download(803, policy.NUGET_CACHE_PREFIX, 3)], {700, 702, 704, 706, 801, 802}),
        ):
            with self.subTest(case):
                self.list_caches([*old, *nuget, *entries])
                self.assertEqual(expected, self.report(run="")[1])

    def test_a_save_deletes_what_it_replaced_only_once_github_lists_it(self):
        mac = policy.cache_prefix(policy.MAC_RID)
        others = [self.cache(201, mac, 2), self.cache(202, mac, 1)]
        key = policy.store_key(RID, "a" * 64, 1)
        old = self.cache(301, f"native-objects-v1-build-{RID}-", 5)
        listing = (self.CACHES + ".later").replace("/", "_")
        for case, now, later, name, deleted in (
            ("the new copy", [*self.entries, old, *others], None, key, {2, 3, 4, 301}),
            ("the new copy shows late", [*self.entries[1:], old, *others], [*self.entries, old, *others], key, {2, 3, 4, 301}),
            ("a listing whose pages disagree first", None, [*self.entries, *others], key, {2, 3, 4}),
            ("the Mac archive", [*self.entries, *others], None, f"{mac}{'a' * 64}-202", {201}),
            ("no new copy", [*self.entries[1:], old, *others], None, key, None),
            ("a longer key", [dict(self.entries[0], key=f"{key}0"), *self.entries[1:]], None, key, None),
            ("the new copy on another ref", [dict(self.entries[0], ref=OWN), *self.entries[1:]], None, key, None),
            ("a name that main does not keep", self.entries, None, "lavapipe-noble-amd64-1", None),
        ):
            with self.subTest(case):
                if later:
                    (self.host / listing).write_text(json.dumps([dict(total_count=len(later), actions_caches=later)]))
                self.list_caches(now or self.entries, total=None if now else 99)
                self.assertEqual(deleted or set(), self.trim(name, code=int(deleted is None)))

    def publish_objects(self, *expired, run=900, missing=(), replaced=()):
        for rid in policy.STORED_RIDS:
            for number, name in zip(self.objects(rid).values(), policy.store_artifacts(rid)):
                listed = [] if name in missing else [
                    {"id": number + 100 * (name in replaced), "name": name, "expired": name in expired}]
                self.answer(f"actions/runs/{run}/artifacts?name={name}&per_page=100", {"artifacts": listed})

    def test_it_hands_on_the_keys_of_the_run_that_is_due(self):
        x64, arm64, windows = (policy.store_key(rid, "c" * 64, 900) for rid in policy.STORED_RIDS)
        kept = dict(self.cache(950, policy.cache_prefix(RID), 0), key=x64)
        both = policy.store_artifacts(RID)
        for case, changes, expected in (
            ("both are equal", {}, {"linux-x64": x64, "linux-arm64": arm64}),
            ("one has no partner", {"status": "no-partner", "partner": None}, {"linux-x64": x64, "linux-arm64": arm64}),
            ("one names no key", {"key": None}, {"linux-arm64": arm64}),
            ("Windows, after its first landing", {"key": None, "windows": (None, 0, 607)}, {"linux-arm64": arm64, "win-x64": windows}),
            ("Windows, beside a stored copy", {"key": None, "windows": (870, 9, 607)}, {"linux-arm64": arm64, "win-x64": windows}),
            ("GitHub lists one already", {"listed": [kept]}, {"linux-arm64": arm64}),
            ("one artifact of the two is gone", {"expired": both[1:]}, {"linux-arm64": arm64}),
            ("one artifact was never there", {"missing": both[:1]}, {"linux-arm64": arm64}),
            # The second attempt replaced it and was cancelled before its own check, so the finding is that of the first.
            ("one artifact is that of a rerun", {"replaced": both[:1]}, {"linux-arm64": arm64}),
        ):
            with self.subTest(case):
                changes = dict(changes)
                self.list_caches([*self.entries, *changes.pop("listed", [])])
                self.publish_objects(*changes.pop("expired", ()), missing=changes.pop("missing", ()),
                                     replaced=changes.pop("replaced", ()))
                if compared := changes.pop("windows", None):
                    partner = dict(zip(("stored", "stored_objects", "job_objects"), compared))
                    self.finding(policy.WINDOWS_RID, status="equal" if compared[0] else "no-partner", partner=partner, key=windows)
                else:
                    shutil.rmtree(self.findings / f"native-object-compare-{policy.WINDOWS_RID}", ignore_errors=True)
                self.finding(**{"status": "equal", "key": x64, **changes})
                self.finding("linux-arm64", status="equal", key=arm64)
                self.report(stores=expected)
                gone = "one artifact" in case
                self.assertEqual(gone, "no longer has" in (self.temp / "summary").read_text())

    def test_objects_that_this_job_may_not_or_cannot_save_leave_the_run_due(self):
        self.finding(status="equal", key=policy.store_key(RID, "c" * 64, 900))
        self.publish_objects()
        self.assertEqual(self.OLDER, self.report(writes="false", done=False)[1])
        (self.host / f"actions/runs/900/artifacts?name={policy.store_artifacts(RID)[0]}&per_page=100".replace("/", "_")).unlink()
        self.report(code=1)
        self.finding(status="equal")
        self.report(writes="false")

    def test_no_store_is_saved_while_an_older_copy_may_be_left(self):
        x64, arm64 = (policy.store_key(rid, "c" * 64, 900) for rid in LINUX)
        self.publish_objects()
        self.finding(status="equal", key=x64)
        self.finding("linux-arm64", status="equal", key=arm64)
        # An earlier job saved the first store and could not delete what it replaced.
        entries = [dict(self.cache(950, policy.cache_prefix(RID), 0), key=x64), *self.entries]
        self.list_caches(entries)
        self.answer("actions/caches/1", 403)
        self.report(code=1)
        self.answer("actions/caches/1", 204)
        self.report(stores={"linux-arm64": arm64})
        self.list_caches([*entries[:-1], dict(entries[-1], created_at="invalid")])
        self.report(code=1)
        self.list_caches(entries, total=99)
        self.report(done=False)
        self.answer(self.CACHES, None)
        self.report(code=1)

    def test_a_finding_from_before_its_last_fields_still_opens_the_switch(self):
        self.answer(policy.LIBRARY_RUNS, {"workflow_runs": []})
        mac = policy.MAC_RID
        self.list_caches([*self.entries, self.cache(201, policy.cache_prefix(mac), 1)])
        for rid, file, gone in ((RID, library_path(RID), 1), (mac, f"objects/{mac}/CMakeFiles/Jolt.dir/body.cpp.o", 201)):
            with self.subTest(rid):
                shutil.rmtree(self.findings)
                self.findings.mkdir()
                self.finding(rid, differences=[file], key=..., artifacts=...)
                calls, deleted = self.report()
                self.assertEqual(self.OLDER | {gone}, deleted)
                issue, = self.opened(calls)
                self.assertEqual({rid}, policy.switched_off([{"title": issue[issue.index("--title") + 1]}]))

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
        self.assertEqual(self.OLDER | {1}, deleted)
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
        old = [self.cache(300 + age, f"native-objects-v1-build-{RID}-", age) for age in (1, 2, 3)]
        self.list_caches([*self.entries, *old])
        for ended, kept in (("2026-12-30T07:30:00Z", {2}), ("2026-12-30T08:00:00.5Z", set())):
            with self.subTest(ended=ended):
                expected = (self.OLDER | {302, 303}) - kept - {300 + age for age in kept}
                self.assertEqual(expected, self.report(ended=ended)[1])

    def test_a_delete_failure_does_not_block_any_other_cache_deletion(self):
        self.finding("linux-arm64")
        mac = policy.cache_prefix(policy.MAC_RID)
        older, newest = self.cache(201, mac, 2), self.cache(202, mac, 1)
        shader = [self.cache(number, "shader-stages-v1-Linux-X64-", age) for number, age in ((203, 2), (204, 1))]
        self.list_caches([*self.entries, older, newest, *shader])
        for status, code in ((404, 0), (403, 1), (0, 1)):
            with self.subTest(status=status):
                self.answer("actions/caches/201", status)
                _, deleted = self.report(code=code)
                self.assertEqual(self.OLDER | {101, 201, 203}, deleted)

        self.list_caches([*self.entries, dict(older, created_at="invalid"), newest, *shader])
        self.assertEqual(self.OLDER | {101, 203}, self.report(code=1)[1])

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
        key = policy.cache_prefix(rid)
        self.list_caches([*self.entries, self.cache(201, key, 2), self.cache(202, key, 1), self.cache(203, key, 0),
                          self.cache(204, key, 3, ref=OWN), self.cache(205, key + "extra-", 3)])
        calls, deleted = self.report(ended="2026-12-30T08:00:00.5Z")
        self.assertEqual(self.OLDER | {201}, deleted)
        issue, = self.opened(calls)
        self.assertEqual({rid}, policy.switched_off([{"title": issue[issue.index("--title") + 1]}]))

    def test_a_windows_difference_deletes_its_store_and_says_what_was_compared(self):
        rid, name = policy.WINDOWS_RID, "src/CMakeFiles/core.dir/ground.cpp.obj"
        self.answer(policy.LIBRARY_RUNS, {"workflow_runs": []})
        stored = {"stored": 870, "stored_objects": 1202, "job_objects": 607}
        for case, differences, partner, said in (
            ("a stored object", [f"objects/{rid}/{name}"], stored, (name, "1202", "607", "actions/runs/870")),
            ("the two jobs", [f"objects/{rid}/{name}"], {**stored, "stored": None, "stored_objects": 0}, (name, "607")),
            ("a planted case", ["planted/A comment in a header"], None, ("A comment in a header", "real cl")),
        ):
            with self.subTest(case):
                self.list_caches([*self.entries, self.cache(301, policy.cache_prefix(rid), 2), self.cache(302, policy.cache_prefix(rid), 1)])
                self.finding(rid, differences=differences, partner=partner)
                calls, deleted = self.report()
                self.assertEqual(self.OLDER | {301, 302}, deleted)
                issue, = self.opened(calls)
                self.assertEqual({rid}, policy.switched_off([{"title": issue[issue.index("--title") + 1]}]))
                for expected in (*said, "actions/runs/900"):
                    self.assertIn(expected, issue[-1])

    def test_a_windows_finding_that_is_not_what_the_check_writes_is_refused(self):
        rid, objects = policy.WINDOWS_RID, ["objects/win-x64/a.cpp.obj"]
        key = policy.store_key(rid, "c" * 64, 900)
        stored = {"stored": 870, "stored_objects": 2, "job_objects": 1}
        for case, changes in (
            ("the partner of a library", {"status": "equal"}),
            ("a difference without a comparison", {"differences": objects, "partner": None}),
            ("a file of the library", {"differences": ["lib/win-x64/khaoz_native.dll"], "partner": stored}),
            ("markup in a planted case", {"differences": ["planted/`@everyone`"], "partner": None}),
            ("equal without a comparison", {"status": "equal", "partner": None}),
            ("equal without a stored copy", {"status": "equal", "partner": {"stored": None, "stored_objects": 0, "job_objects": 1}}),
            ("nothing was compared", {"status": "no-partner", "partner": {**stored, "stored_objects": 0, "job_objects": 0}, "key": key}),
            ("a key without a comparison", {"status": "no-partner", "partner": None, "key": key}),
            ("a run that is no number", {"status": "equal", "partner": {**stored, "stored": "7; x"}}),
            ("no word about a key and its artifacts", {"status": "equal", "partner": stored, "key": ..., "artifacts": ...}),
        ):
            with self.subTest(case):
                self.finding(rid, **changes)
                calls, deleted = self.report(code=1, done=True)
                self.assertEqual(([], self.OLDER), (self.opened(calls), deleted))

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
                self.assertEqual(set(), self.report(done=False)[1])
                self.finding()
                self.assertEqual(set(), self.report(code=1)[1])

    def test_a_finding_that_is_not_what_the_check_writes_is_refused(self):
        own = policy.store_key(RID, "c" * 64, 900)
        self.publish_objects()
        for case, changes in (
            ("another commit", {"commit": "0" * 40}),
            ("another platform", {"rid": "linux-arm64"}),
            ("a path outside the platform", {"differences": ["lib/linux-x64/../../x"]}),
            ("markup as a path", {"differences": ["lib/linux-x64/`@everyone`"]}),
            ("a difference without files", {"differences": []}),
            ("an extra field", {"note": "run this"}),
            ("a run that is no number", {"partner": {"run": "7; x", "attempt": 1, "commit": "0" * 40,
                                                     "reused_objects": 1}}),
            ("a key behind a red check", {"key": own}),
            ("a key behind an unreadable check", {"status": "unreadable", "key": own}),
            ("the key of another platform", {"status": "equal", "key": policy.store_key("linux-arm64", "c" * 64, 900)}),
            ("the key of another run", {"status": "equal", "key": policy.store_key(RID, "c" * 64, 901)}),
            ("the key of a longer run", {"status": "equal", "key": f"{own}1"}),
            ("a key with another digest", {"status": "equal", "key": policy.store_key(RID, "C" * 64, 900)}),
            ("a key with a second line", {"status": "equal", "key": f"{own}\ndone=true"}),
            ("a key that is no text", {"status": "equal", "key": [own]}),
            ("no word about a key", {"status": "equal", "key": ...}),
            ("no word about the artifacts", {"status": "equal", "key": own, "artifacts": ...}),
            ("a key without artifacts", {"status": "equal", "key": own, "artifacts": None}),
            ("an artifact that is no number", {"status": "equal", "key": own, "artifacts": {"build": "1\ndone=true", "worlddata": 2}}),
            ("one artifact", {"status": "equal", "key": own, "artifacts": {"build": 1}}),
            ("the names of the artifacts alone", {"status": "equal", "key": own, "artifacts": ["build", "worlddata"]}),
            ("the names of the first fields alone", ["rid", "status", "commit", "differences", "partner"]),
        ):
            with self.subTest(case):
                self.finding(**changes if isinstance(changes, dict) else {})
                if isinstance(changes, list):
                    next(self.findings.rglob("*.json")).write_text(json.dumps(changes))
                calls, deleted = self.report(code=1, done=True)
                self.assertEqual([], self.opened(calls))
                self.assertEqual(self.OLDER, deleted)


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(ReportTests))


if __name__ == "__main__":
    unittest.main()
