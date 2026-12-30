#!/usr/bin/env python3
"""Exercise the object cache decisions of Product CI against owned stages and a fake GitHub."""

import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest

from side_by_side import SideBySide

fixtures = runpy.run_path(str(Path(__file__).with_name("pack-stage-fixture.py")))
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import native_object_policy as policy
from native_stage import LIBRARIES, library_path, read_inventory, sha256, symbol_path, write_inventory

SCRIPTS = Path(__file__).resolve().parents[1]
RID = "linux-x64"
LINUX = ["linux-x64", "linux-arm64"]

GH = """#!{python}
import json, os, sys
from pathlib import Path

args = sys.argv[1:]
host = Path(os.environ['FIXTURE_HOST'])
endpoint = args[-1].removeprefix('repos/APKiwiOrg/KhaozEngine/')
if args[:2] == ['run', 'list']:
    if os.environ.get('FIXTURE_LISTING_FAILS'):
        sys.exit('gh: not found (HTTP 404)')
    print((host / 'runs.json').read_text())
elif args[:1] == ['api']:
    name = 'issues' if endpoint.startswith('issues?') else endpoint.replace('/', '_')
    if not (host / name).exists():
        sys.exit('gh: not found (HTTP 404)')
    if '--include' in args:
        sys.stdout.buffer.write(b'HTTP/2 200 OK\\r\\n\\r\\n')
    sys.stdout.buffer.write((host / name).read_bytes())
else:
    sys.exit(2)
"""

# The resolver waits between its reads of a job listing, which no fixture needs.
PROMPT = """import runpy, sys, time
wait = time.sleep
time.sleep = lambda seconds: wait(min(seconds, 0.01))
sys.argv = sys.argv[1:]
sys.path.insert(0, sys.argv[0].rpartition('/')[0])
runpy.run_path(sys.argv[0], run_name='__main__')
"""


class Fixture(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name).resolve()
        self.repo = self.temp / "repo"
        (self.repo / "scripts").mkdir(parents=True)
        fixtures["copy_validation"](self.repo)
        for name in ("native-object-cache.py", "native_object_policy.py"):
            shutil.copy2(SCRIPTS / name, self.repo / "scripts")
        self.git("init", "-q")
        self.git("add", "native")
        self.git("commit", "-qm", "Native inputs")
        self.git("remote", "add", "origin", "https://github.com/APKiwiOrg/KhaozEngine")
        self.commit = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/origin/main", self.commit)
        self.host = self.temp / "github"
        self.host.mkdir()
        binary = self.temp / "bin"
        binary.mkdir()
        gh = binary / "gh"
        gh.write_text(GH.format(python=sys.executable))
        gh.chmod(0o755)
        self.summary = self.temp / "summary"
        self.summary.touch()
        self.runs, self.reruns = [], []
        self.env = {**os.environ, "PATH": f"{binary}{os.pathsep}{os.environ['PATH']}", "FIXTURE_HOST": str(self.host),
                    "GITHUB_STEP_SUMMARY": str(self.summary), "GITHUB_EVENT_NAME": "workflow_dispatch",
                    "PYTHONDONTWRITEBYTECODE": "1", "TMPDIR": str(self.temp)}
        self.publish_listing()

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
             "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args], cwd=self.repo, text=True).strip()

    def stage(self, name, *, reused=0, changed=(), commit_source=True):
        """A complete stage of this commit, with one byte appended to each file named in changed."""
        stage = self.temp / name
        fixtures["write_stage"](self.repo, stage)
        inventory = read_inventory(stage)
        for rid, entry in inventory.items():
            entry["reused_objects"] = reused if rid.startswith("linux-") else 0
            for asset in [entry["library"], *entry["symbols"]]:
                if asset["path"] in changed:
                    path = stage / asset["path"]
                    path.write_bytes(path.read_bytes() + b"x")
                    asset.update(size=path.stat().st_size, sha256=sha256(path))
        write_inventory(stage, inventory)
        return stage

    def part(self, stage, rid=RID):
        destination = self.temp / f"part-{stage.name}-{rid}"
        inventory = read_inventory(stage)
        for kind in ("lib", "symbols"):
            shutil.copytree(stage / kind / rid, destination / kind / rid)
        write_inventory(destination, {rid: inventory[rid]})
        return destination

    def publish(self, stage, *, run_id, event="merge_group", commit=None, day=3, checkout=None):
        jobs = fixtures["publish_stage"](self.host, run_id, stage, commit or self.commit, event=event,
                                         checkout=checkout)
        self.runs.append(dict(databaseId=run_id, createdAt=f"2026-12-{day:02}T00:00:00Z", event=event,
                              headSha=commit or self.commit))
        self.publish_listing()
        return jobs

    def publish_pull_request(self, stage, *, run_id, day=3, head=None):
        """A pull request run tests GitHub's merge of its branch into main, from a branch of this repository."""
        head = head or self.git("commit-tree", "HEAD^{tree}", "-p", self.commit, "-m", f"Branch {run_id}")
        merge = self.git("commit-tree", "HEAD^{tree}", "-p", self.commit, "-p", head, "-m", f"Merge {run_id}")
        self.git("update-ref", f"refs/remotes/origin/feature/{run_id}", head)
        inventory = read_inventory(stage)
        for entry in inventory.values():
            entry["source"]["commit"] = merge
        write_inventory(stage, inventory)
        return self.publish(stage, run_id=run_id, event="pull_request", commit=head, checkout=merge, day=day)

    def another_tree(self):
        """A commit after a change outside native/, so the native inputs stay and the tree does not."""
        (self.repo / "notes.md").write_text("notes")
        self.git("add", "notes.md")
        self.git("commit", "-qm", "Docs")

    def spoil(self, jobs, how):
        """Change what GitHub serves for a published run, as an outage or a changed format would."""
        package = jobs["Package: native"]
        log = self.host / f"actions_jobs_{package}_logs"
        archive = self.host / f"actions_artifacts_{package + 100}_zip"
        listing = next(path for path in self.host.glob("actions_runs_*_jobs?per_page=100")
                       if package in [job["id"] for job in json.loads(path.read_text())["jobs"]])
        if how == "log answers 404":
            log.unlink()
        elif how == "log words its upload differently":
            log.write_text(log.read_text().replace("SHA256 digest of uploaded artifact is", "Uploaded with digest"))
        elif how == "log names no checkout":
            log.write_text(log.read_text().replace("Syncing repository", "Fetching repository"))
        elif how == "artifact differs from its logged digest":
            with archive.open("ab") as stream:
                stream.write(b"x")
        elif how == "artifact expired":
            archive.unlink()
        elif how == "job listing is incomplete":
            recorded = json.loads(listing.read_text())
            listing.write_text(json.dumps({**recorded, "total_count": recorded["total_count"] + 1}))
        elif how == "comes from a fork":
            run = json.loads(listing.read_text())["jobs"][0]["run_id"]
            for path in (self.host / f"actions_runs_{run}", self.host / f"actions_runs_{run}_attempts_1"):
                path.write_text(json.dumps({**json.loads(path.read_text()), "head_repository": {"id": 77}}))
        elif how in ("is being rerun", "failed when rerun"):
            run = json.loads(listing.read_text())["jobs"][0]["run_id"]
            taken = next(item for item in self.runs if item["databaseId"] == run)
            self.runs.remove(taken)
            self.publish_listing()
            self.reruns.append({"id": run, "event": taken["event"], "head_sha": taken["headSha"], "run_attempt": 2,
                                "conclusion": "failure" if how == "failed when rerun" else None})
        elif how == "built no library":
            recorded = json.loads(listing.read_text())
            next(job for job in recorded["jobs"] if job["id"] == package)["conclusion"] = "skipped"
            listing.write_text(json.dumps(recorded))
        else:
            raise ValueError(how)

    def withdraw_runs(self):
        self.runs, self.reruns = [], []
        self.publish_listing()
        for path in self.host.glob("actions_*"):
            path.unlink()

    def publish_listing(self):
        (self.host / "runs.json").write_text(json.dumps(self.runs))

    def run_script(self, *args, code=0, **environment):
        result = subprocess.run([sys.executable, "-B", "-c", PROMPT, str(self.repo / "scripts/native-object-cache.py"),
                                 *args],
                                cwd=self.repo, env={**self.env, **environment}, capture_output=True, text=True,
                                timeout=60)
        self.assertEqual(code, result.returncode, result.stdout + result.stderr)
        return dict(line.split("=", 1) for line in result.stdout.splitlines() if "=" in line)


class SwitchTests(Fixture):
    def setUp(self):
        super().setUp()
        self.publish_library_runs()

    def publish_library_runs(self, *runs, total=None):
        """Dispatch runs of main, each with the conclusion of its byte check jobs, newest last."""
        listed = []
        for number, (conclusion, checks, *changes) in enumerate(runs):
            run = dict(id=900 + number, run_attempt=1, head_sha=self.commit, head_branch="main",
                       event="workflow_dispatch", status="completed" if conclusion else "in_progress",
                       conclusion=conclusion, display_title=policy.RUN_TITLE,
                       head_repository=dict(full_name="APKiwiOrg/KhaozEngine"))
            run.update(*changes)
            attempt = run["run_attempt"]
            jobs = [dict(id=run["id"] * 10 + index, run_id=run["id"], run_attempt=attempt, head_sha=self.commit,
                         name=f"Test: native-object-bytes-{rid}", conclusion=check)
                    for index, (rid, check) in enumerate(zip(LINUX, checks))]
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
            ("a newer one runs for the first time", [failed, (None, (None, "success"))], ["linux-arm64"]),
        ):
            with self.subTest(case):
                self.publish_library_runs(*runs)
                self.assertEqual(expected, self.switch(issues=[]))

    def test_a_library_run_that_cannot_be_read_compiles_everything(self):
        def jobs_lost():
            self.publish_library_runs(("success", ("success", "success")))
            next(self.host.glob("actions_runs_900_*")).unlink()

        for case, spoil in (
            ("the runs", lambda: (self.host / policy.LIBRARY_RUNS.replace("/", "_")).unlink()),
            ("its jobs", jobs_lost),
            ("older than the listed runs", lambda: self.publish_library_runs(total=101)),
        ):
            with self.subTest(case):
                spoil()
                self.assertEqual([], self.switch(issues=[]))


class CompareTests(Fixture):
    def setUp(self):
        """The native inputs land as on main, by a merge commit whose second parent is the head of the pull request."""
        super().setUp()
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

    def compare(self, fresh, *, code=0, rid=RID, reused=None, **environment):
        """Run the check. Its count of reused objects is that of the partner unless the case names another."""
        finding = self.temp / "finding" / f"{rid}.json"
        for head in self.git("rev-list", "--all", "HEAD").split():
            finished = [{"id": run["databaseId"], "event": run["event"], "run_attempt": 1, "conclusion": "success"}
                        for run in self.runs if run["headSha"] == head]
            path = f"actions_workflows_product-ci.yml_runs?head_sha={head}&per_page=100"
            (self.host / path).write_text(json.dumps(
                {"workflow_runs": finished + [run for run in self.reruns if run["head_sha"] == head]}))
        outputs = self.run_script("compare", "--rid", rid, "--stage", str(self.part(fresh, rid)),
                                  "--finding", str(finding), code=code, **environment)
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
        finding = self.compare(self.stage("fresh"))
        self.assertEqual(("equal", []), (finding["status"], finding["differences"]))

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
                finding = self.compare(self.stage(f"fresh-{case}"), code=1)
                self.assertEqual(("different", 41), (finding["status"], finding["partner"]["run"]))

    def test_a_library_run_is_no_partner(self):
        self.publish_pull_request(self.stage("landing"), run_id=41, day=2, head=self.head)
        # It compiled from nothing too, so it says nothing about the cache.
        self.publish(self.stage("changed", changed=[library_path(RID)]), run_id=42, event="workflow_dispatch", day=3)
        finding = self.compare(self.stage("fresh"))
        self.assertEqual(("equal", 41), (finding["status"], finding["partner"]["run"]))

    def test_a_run_from_a_fork_is_passed_over(self):
        self.publish_pull_request(self.stage("landing", reused=2), run_id=41, day=2, head=self.head)
        self.spoil(self.publish_pull_request(self.stage("fork", changed=[library_path(RID)]), run_id=40, day=3,
                                             head=self.head), "comes from a fork")
        finding = self.compare(self.stage("fresh"))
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
                finding = self.compare(self.stage(f"fresh-{case}"), code=0 if expected[0] == "equal" else 1, reused=0)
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
                finding = self.compare(self.stage(f"fresh-{case}"))
                self.assertEqual(("no-partner", None), (finding["status"], finding["partner"]))
                self.assertIn(RID, self.summary.read_text())

    def test_a_partner_that_cannot_be_read_is_red_and_no_missing_partner(self):
        for case in ("log answers 404", "log words its upload differently", "log names no checkout",
                     "artifact differs from its logged digest", "job listing is incomplete"):
            with self.subTest(case):
                self.withdraw_runs()
                self.spoil(self.publish(self.stage(f"partner-{case}", changed=[library_path(RID)]), run_id=42), case)
                finding = self.compare(self.stage(f"fresh-{case}"), code=1)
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
        ):
            with self.subTest(case):
                self.withdraw_runs()
                older = self.publish_pull_request(self.stage(f"older-{case}", reused=2, changed=pull_request[0]),
                                                  run_id=40, day=1, head=self.head)
                newer = self.publish(self.stage(f"newer-{case}", reused=1, changed=merge_group[0]), run_id=42, day=2)
                for jobs, how in ((older, pull_request[1]), (newer, merge_group[1])):
                    if how:
                        self.spoil(jobs, how)
                finding = self.compare(self.stage(f"fresh-{case}"), code=0 if expected[0] == "equal" else 1)
                self.assertEqual(expected, (finding["status"], finding["partner"]["run"]))

    def test_a_listing_that_fails_is_an_error_and_no_missing_partner(self):
        self.assertIsNone(self.compare(self.stage("fresh"), code=1, FIXTURE_LISTING_FAILS="1"))

    def test_a_build_with_reused_objects_is_no_reference(self):
        self.assertIsNone(self.compare(self.stage("fresh", reused=3), code=1))


class TakeOverTests(Fixture):
    def take_over(self):
        destination = self.temp / "taken"
        shutil.rmtree(destination, ignore_errors=True)
        outputs = self.run_script("takeover", str(destination))
        return json.loads(outputs["rids"]), json.loads(outputs["producers"]), destination

    def verify(self, stage, rid, producers, code=0):
        self.run_script("verify-takeover", "--rid", rid, "--producers", json.dumps(producers), str(stage), code=code)

    def test_a_stage_of_the_same_tree_is_taken_over_into_the_package_of_this_commit(self):
        self.publish_pull_request(self.stage("landing", reused=5), run_id=42)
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
        inventory["osx-arm64"]["reused_objects"] = 2
        write_inventory(stage, inventory)
        self.publish(stage, run_id=42)
        self.assertEqual(["win-x64"], self.take_over()[0])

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
                entries = [dict(id=start + age, key=f"native-objects-v1-{job}-{rid}-hash-{age}") for age in (1, 2, 3, 4)]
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

    def report(self, code=0):
        result = subprocess.run(
            [sys.executable, "-B", str(SCRIPTS / "native-object-report.py"), str(self.findings)], cwd=self.temp,
            env={**os.environ, "PATH": f"{self.temp / 'bin'}{os.pathsep}{os.environ['PATH']}",
                 "FIXTURE_HOST": str(self.host), "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine",
                 "LIBRARY_RUN_ID": "900", "LIBRARY_HEAD_SHA": self.head, "PYTHONDONTWRITEBYTECODE": "1"},
            capture_output=True, text=True, timeout=60)
        self.assertEqual(code, result.returncode, result.stdout + result.stderr)
        calls = [json.loads(line) for line in (self.host / "calls").read_text().splitlines()]
        deleted = {int(call[-1].rpartition("/")[2]) for call in calls if "DELETE" in call}
        return calls, deleted

    def opened(self, calls):
        return [call for call in calls if call[:2] in (["issue", "create"], ["issue", "comment"])]

    def test_without_a_difference_the_two_newest_entries_of_each_prefix_stay(self):
        for case, changes in (
            ("equal", {"status": "equal"}),
            ("no partner", {"status": "no-partner", "partner": None}),
            ("unreadable", {"status": "unreadable", "partner": None}),
            ("unreadable behind an older partner", {"status": "unreadable"}),
            ("a red run without findings", None),
        ):
            with self.subTest(case):
                (self.host / "calls").unlink(missing_ok=True)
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

    def test_an_open_switch_gets_a_comment_instead_of_a_second_issue(self):
        self.finding()
        self.answer("issues?labels=native-object-cache-off&state=open&per_page=100",
                    [{"number": 31, "title": "linux-x64 differs"}])
        calls, _ = self.report()
        issue, = self.opened(calls)
        self.assertEqual(["issue", "comment", "31"], issue[:3])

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
                (self.host / "calls").unlink(missing_ok=True)
                self.finding(**changes)
                calls, deleted = self.report(code=1)
                self.assertEqual([], self.opened(calls))
                self.assertEqual({3, 4, 13, 14, 103, 104, 113, 114}, deleted)


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(case)
                      for case in (SwitchTests, CompareTests, TakeOverTests, ReportTests))


if __name__ == "__main__":
    unittest.main()
