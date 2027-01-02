"""Owned stages and a fake GitHub for the tests of the native object cache."""

from datetime import datetime, timezone
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from zipfile import ZipFile

fixtures = runpy.run_path(str(Path(__file__).with_name("pack-stage-fixture.py")))
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from native_stage import read_inventory, sha256, write_inventory

SCRIPTS = Path(__file__).resolve().parents[1]
RID = "linux-x64"
TODAY = datetime.now(timezone.utc).isoformat()
RERUNS = {"is being rerun": None, "failed when rerun": "failure", "passed again after the first list": "success"}
MAC_NOTICE_INPUTS = [f"third_party/fixture/src/translation_unit_{index:04d}.cpp" for index in range(1500)]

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
    if (advance := host / (name + '.advance')).exists():
        for endpoint, response in json.loads(advance.read_text()).items():
            (host / endpoint).write_text(json.dumps(response))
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
        for name in ("native_object_cache.py", "native_macos_toolchain.py", "native_msvc_toolchain.py",
                     "native_build_tools.py", "compare-object-stores.py", "msvc_static_locals.py"):
            shutil.copy2(fixtures["NATIVE_SCRIPTS"] / name, self.repo / "native/scripts")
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

    def publish_upload(self, run, job_id, name, files, *, conclusion="success", keep_results=False):
        listing = self.host / f"actions_runs_{run}_attempts_1_jobs?per_page=100"
        recorded = json.loads(listing.read_text())
        job = next(row for row in recorded["jobs"] if row["id"] == job_id)
        upload = job["steps"][-1]
        action = next(step["name"] for step in job["steps"] if "Run actions/upload-artifact@" in step["name"])
        job["steps"].append(dict(upload, number=upload["number"] + 1, conclusion=conclusion,
                                 name=f"Keep test results: {name}" if keep_results else action))
        listing.write_text(json.dumps(recorded))
        (self.host / f"actions_jobs_{job_id}").write_text(json.dumps(job))
        artifact_id = job_id + 200 + upload["number"]
        archive = self.host / f"actions_artifacts_{artifact_id}_zip"
        rows = [f"##[group]{action}", f"  name: {name}", "##[endgroup]"]
        if conclusion == "success":
            with ZipFile(archive, "w") as bundle:
                for path, contents in files.items():
                    bundle.writestr(path, contents)
            rows.extend((f"SHA256 digest of uploaded artifact is {sha256(archive)}",
                         f"Artifact {name} has been successfully uploaded! Final size is {archive.stat().st_size} bytes. "
                         f"Artifact ID is {artifact_id}"))
        with (self.host / f"actions_jobs_{job_id}_logs").open("a") as log:
            log.writelines(f"2026-01-01T00:00:00Z {row}\n" for row in rows)
        return archive

    def list_objects(self, rid, build, worlddata, *, run=77):
        """The artifacts with the objects of both jobs that GitHub lists for a library run, by number and whether it expired."""
        for job, listed in (("build", build), ("worlddata", worlddata)):
            (self.host / f"actions_runs_{run}_artifacts?name=native-objects-{job}-{rid}&per_page=100").write_text(json.dumps(
                {"artifacts": [{"id": number, "expired": expired} for number, expired in listed.items()]}))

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
        elif how in RERUNS:
            run = json.loads(listing.read_text())["jobs"][0]["run_id"]
            taken = next(item for item in self.runs if item["databaseId"] == run)
            self.runs.remove(taken)
            self.publish_listing()
            self.rerun(run, taken["headSha"], taken["event"], conclusion=RERUNS[how])
        elif how == "built no library":
            recorded = json.loads(listing.read_text())
            next(job for job in recorded["jobs"] if job["id"] == package)["conclusion"] = "skipped"
            listing.write_text(json.dumps(recorded))
        else:
            raise ValueError(how)

    def rerun(self, run, head, event="pull_request", *, conclusion="failure", first="success", created=TODAY):
        """List a second attempt of a run, after a first one that ended as named."""
        self.reruns.append({"id": run, "event": event, "head_sha": head, "run_attempt": 2, "created_at": created,
                            "conclusion": conclusion})
        (self.host / f"actions_runs_{run}_attempts_1").write_text(json.dumps({"id": run, "conclusion": first}))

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
