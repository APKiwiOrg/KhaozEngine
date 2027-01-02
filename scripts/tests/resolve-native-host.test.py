#!/usr/bin/env python3
"""Exercise the host stage resolver with owned native inputs and fake external tools."""

import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import textwrap
from types import SimpleNamespace
import unittest
from unittest import mock
from zipfile import ZipFile

from side_by_side import SideBySide

fixtures = runpy.run_path(str(Path(__file__).with_name("pack-stage-fixture.py")))
from native_stage import LIBRARIES, abi_version, library_path, read_inventory, sha256, write_inventory

RID = "linux-x64"
ROOT = Path(__file__).resolve().parents[2]
UPLOAD = fixtures["UPLOAD"]
LOCAL_INCREMENTAL = ("--allow-local-build", "--allow-reused-objects")


class ResolverFixture(unittest.TestCase):
    """A repository with a native tree, its published stages and a fake GitHub that serves them."""

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name).resolve()
        self.repo = self.temp / "repo"
        (self.repo / "scripts").mkdir(parents=True)
        fixtures["copy_validation"](self.repo)
        host_module = Path(__file__).resolve().parents[1] / "native_host_stage.py"
        if host_module.exists():
            shutil.copy2(host_module, self.repo / "scripts")
        self.install_fake_build()
        self.git("init", "-q")
        self.git("add", "native")
        self.git("commit", "-qm", "Native inputs")
        self.source = self.git("rev-parse", "HEAD:native")
        self.commit = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/origin/main", self.commit)
        self.stage = self.temp / "complete stage"
        fixtures["write_stage"](self.repo, self.stage)

        self.hosted = self.temp / "hosted"
        self.hosted.mkdir()
        self.write_parts(self.stage, self.hosted)
        self.part = self.hosted / ("khaoz-native-stage-" + RID)
        shutil.copy2(self.stage / "inventory.json", self.hosted / "inventory.json")

        binary = self.temp / "bin"
        binary.mkdir()
        gh = binary / "gh"
        gh.write_text(f"""#!{sys.executable}
import json, os, shutil, sys
from pathlib import Path

args = sys.argv[1:]
host = Path(os.environ['FIXTURE_HOST'])
endpoint = args[-1].removeprefix('repos/APKiwiOrg/KhaozEngine/') if args[:1] == ['api'] else ' '.join(args[:2])
with (host / 'requests').open('a') as stream:
    print(endpoint, file=stream)
failures = json.loads(os.environ.get('FIXTURE_ERRORS', '{{}}')).get(endpoint)
if failures is None and endpoint == os.environ.get('FIXTURE_FAILED_ENDPOINT'):
    failures = os.environ.get('FIXTURE_FAILURES', 'Server Error (HTTP 502)').split('|')
if failures:
    progress = host / ('failures-' + endpoint.replace('/', '_'))
    index = int(progress.read_text()) if progress.exists() else 0
    progress.write_text(str(index + 1))
    if error := failures[min(index, len(failures) - 1)]:
        error, _, headers = error.partition('\\n')
        if '--include' in args and headers:
            print('HTTP/2 ' + error.rpartition('HTTP ')[2].rstrip(')') + ' Failure')
            print(headers + '\\r\\n', flush=True)
        if endpoint.endswith('/zip'):
            sys.stdout.buffer.write(b'partial archive download')
        print('gh: ' + error, file=sys.stderr)
        sys.exit(1)
if args[:2] == ['run', 'list']:
    heads = json.loads(os.environ.get('FIXTURE_HEADS', '{{}}'))
    events = json.loads(os.environ.get('FIXTURE_EVENTS', '{{}}'))
    status = args[args.index('--status') + 1]
    unfinished = json.loads(os.environ.get('FIXTURE_UNFINISHED', '{{}}'))
    runs = json.loads(os.environ.get('FIXTURE_RUNS', '[42]')) if status == 'success' else unfinished.get(status, [])
    if os.environ.get('FIXTURE_ENDS'):
        ended = host / 'ended'
        if ended.exists():
            runs = sum(unfinished.values(), []) if status == 'success' else []
        ended.touch()
    print(json.dumps([dict(databaseId=run, createdAt='2026-12-03T00:00:00Z', event=events.get(str(run), 'push'),
                           headSha=heads.get(str(run), os.environ['FIXTURE_COMMIT'])) for run in runs]
                     if os.environ.get('FIXTURE_HOSTED') == 'true' else []))
elif args[:1] == ['api']:
    if '--include' in args:
        sys.stdout.buffer.write(b'HTTP/2 200 OK\\nContent-Type: application/octet-stream\\r\\n\\r\\n')
    name = endpoint.replace('/', '_')
    reads = host / ('reads-' + name)
    index = int(reads.read_text()) if reads.exists() else 0
    reads.write_text(str(index + 1))
    staged = host / f'{{name}}.read{{index}}'
    sys.stdout.buffer.write((staged if staged.exists() else host / name).read_bytes())
elif args[:2] == ['run', 'download'] and os.environ.get('FIXTURE_NAMED') == 'true':
    name, destination = args[-3], Path(args[-1])
    if name == 'khaoz-native-package':
        shutil.copy2(host / 'inventory.json', destination)
    elif name == 'khaoz-native-stage-*':
        for part in host.glob(name):
            shutil.copytree(part, destination / part.name)
    else:
        shutil.copytree(host / name, destination, dirs_exist_ok=True)
else:
    sys.exit(2)
""")
        gh.chmod(0o755)
        self.env = {
            **os.environ,
            "CI": "",
            "GITHUB_ACTIONS": "",
            "PATH": f"{binary}{os.pathsep}{os.environ['PATH']}",
            "KHAOZ_NATIVE_STAGE": "",
            "XDG_CACHE_HOME": str(self.temp / "cache"),
            "TMPDIR": str(self.temp),
            "FIXTURE_HOST": str(self.hosted),
            "FIXTURE_COMMIT": self.commit,
            "FIXTURE_LIB": str(self.stage / library_path(RID)),
        }
        self.binary = binary
        self.delays = self.temp / "sleeps"
        self.delays.touch()

    @staticmethod
    def write_parts(stage, root):
        inventory = read_inventory(stage)
        for rid in LIBRARIES:
            part = root / ("khaoz-native-stage-" + rid)
            part.mkdir(parents=True)
            for kind in ("lib", "symbols"):
                shutil.copytree(stage / kind / rid, part / kind / rid)
            write_inventory(part, {rid: inventory[rid]})

    def publish(self, *, substituted=False, run_id=42, commit=None, checkout=None, event="push", stage=None, branch="main"):
        jobs = fixtures["publish_stage"](self.hosted, run_id, stage or self.stage, commit or self.commit,
                                         checkout=checkout, event=event, branch=branch)
        if substituted:
            artifact = jobs[f"Build: native-{RID}"] + 100
            with ZipFile(self.hosted / f"actions_artifacts_{artifact}_zip", "a") as zip_file:
                zip_file.comment = b"Replacement archive with identical inventory and library bytes"
        return jobs

    def install_fake_build(self):
        scripts = self.repo / "native/scripts"
        shutil.copy2(ROOT / "native/CMakePresets.json", self.repo / "native")
        (scripts / "native_build_tools.py").write_text("""
from pathlib import Path
import sys

def install(recipe, rid, destination, *, archive_cache):
    return {"cmake": Path(sys.executable), "ninja": Path(sys.executable)}
""")
        checker = scripts / "check-native-abi.py"
        checker.write_text("import sys\nif '--binary' in sys.argv:\n    sys.exit(0)\n" + checker.read_text())
        (scripts / "build-qualified.py").write_text("""import json, shutil, sys
from pathlib import Path
from native_source import source_identity
from native_stage import LIBRARIES, sha256
rid, preset, path, domains = sys.argv[1:5]
import os
expected_domains = os.environ.get('FIXTURE_DOMAINS', 'physics')
assert preset == os.environ['FIXTURE_PRESET'] and domains == f'--domains={expected_domains}', (rid, preset, domains)
assert '--library-only' in sys.argv, sys.argv
options = json.loads((Path(__file__).parents[1] / 'CMakePresets.json').read_text())
assert preset in {option['name'] for option in options['configurePresets']}
if os.environ.get('FIXTURE_BUILD_REFUSED'):
    sys.exit(2)
build = Path(path)
build.mkdir(parents=True)
library = build / LIBRARIES[rid]
shutil.copyfile(os.environ['FIXTURE_LIB'], library)
receipt = dict(rid=rid, domains=expected_domains.split(';'), source=source_identity(),
               build_library_sha256=sha256(library))
(build / 'qualified-build.json').write_text(json.dumps(receipt))
""")

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
             "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args],
            cwd=self.repo, text=True, env={**os.environ, "GIT_AUTHOR_DATE": "2026-12-02T00:00:00Z",
                                          "GIT_COMMITTER_DATE": "2026-12-02T00:00:00Z"},
        ).strip()

    def resolve(self, *args, code=0, rid=RID, hosted_only=False, **environment):
        environment.setdefault("FIXTURE_LIB", str(self.stage / library_path(rid)) if rid in LIBRARIES else "")
        environment.setdefault("FIXTURE_PRESET", RID)
        environment["FIXTURE_SLEEP_LOG"] = str(self.delays)
        entrypoint = """import json, os, runpy, subprocess, sys
from datetime import date
from pathlib import Path
now = 0
real_run = subprocess.run
retry_runtime = json.loads(os.environ.get('FIXTURE_RETRY_RUNTIME', '{}'))
seen = set()
def timed_run(command, *args, **kwargs):
    global now
    if command[:2] == ['gh', 'api']:
        endpoint = command[-1].removeprefix('repos/APKiwiOrg/KhaozEngine/')
        if endpoint in seen:
            now += retry_runtime.get(endpoint, 0)
        seen.add(endpoint)
    return real_run(command, *args, **kwargs)
def fake_sleep(seconds):
    global now
    now += seconds
    with Path(os.environ['FIXTURE_SLEEP_LOG']).open('a') as stream:
        print(seconds, file=stream)
sys.argv = sys.argv[1:]
sys.path.insert(0, str(Path(sys.argv[0]).parent))
main = runpy.run_path(sys.argv[0])['main']
if host := os.environ.get('FIXTURE_HOST_RID'):
    import native_host_stage
    native_host_stage.host_rid = lambda: host
main.__globals__.update(sleep=fake_sleep, monotonic=lambda: now, time=lambda: 1000 + now,
                        run_window_start=lambda: date(2026, 11, 25))
subprocess.run = timed_run
sys.exit(main())
"""
        mode = ("--hosted-only",) if hosted_only else ("--host", "--rid", rid)
        result = subprocess.run(
            [sys.executable, "-B", "-c", entrypoint, "scripts/resolve-native-stage.py", *mode, *args],
            cwd=self.repo, text=True, capture_output=True, env={**self.env, **environment},
        )
        self.assertEqual(result.returncode, code, result.stderr)
        if code:
            self.assertEqual(result.stdout, "")
            return result.stderr
        return Path(result.stdout.strip())

    def toolchain(self):
        for name in ("cmake", "ninja", "c++"):
            path = self.binary / name
            path.write_text("#!/bin/sh\nexit 0\n")
            path.chmod(0o755)
        self.env.update(CXX=str(self.binary / "c++"))

    def commit_native(self, name, text):
        (self.repo / "native" / name).write_text(text)
        self.git("add", f"native/{name}")
        self.git("commit", "-qm", f"Change native {name}")
        return self.git("rev-parse", "HEAD")

    def add_package(self, job, stage, name):
        """Put a package of this stage with its receipt into the uploaded artifact, and log the new digest."""
        archive = self.hosted / f"actions_artifacts_{job + 100}_zip"
        log = self.hosted / f"actions_jobs_{job}_logs"
        package = self.temp / "packing.nupkg"
        with ZipFile(package, "w") as content:
            for rid, library in LIBRARIES.items():
                content.write(stage / library_path(rid), f"runtimes/{rid}/native/{library}")
        before = sha256(archive)
        with ZipFile(archive, "a") as artifact:
            artifact.write(package, f"feed/{name}")
            artifact.writestr("receipt.json", json.dumps(dict(
                archive=name, sha256=sha256(package), source=read_inventory(stage)[RID]["source"])))
        log.write_text(log.read_text().replace(before, sha256(archive)))


class ResolveHostTests(ResolverFixture):
    def test_explicit_stage_wins_over_cached_stage(self):
        cache = self.temp / "cache/khaozengine/native-stage" / self.source
        shutil.copytree(self.stage, cache)
        self.assertEqual(self.resolve(KHAOZ_NATIVE_STAGE=str(self.part)), self.part / "lib" / RID)

    def test_stage_reuse_requires_an_explicit_opt_in(self):
        for reuse in ({}, {"reused_objects": 3}):
            with self.subTest(reuse=reuse):
                inventory = read_inventory(self.part)
                inventory[RID].pop("reused_objects", None)
                inventory[RID].update(reuse)
                write_inventory(self.part, inventory)
                environment = {"KHAOZ_NATIVE_STAGE": str(self.part)}
                self.resolve(code=21, **environment)
                self.assertEqual(self.resolve("--allow-reused-objects", **environment), self.part / "lib" / RID)

    def test_hosted_release_skips_stages_without_a_fresh_compile(self):
        carried = {"reused_objects": 0, "taken_over": {"run": 41, "attempt": 1, "commit": self.commit}}
        for reuse in ({}, {"reused_objects": 3}, carried):
            with self.subTest(reuse=reuse):
                entries = read_inventory(self.stage)
                entries[RID].pop("reused_objects", None)
                entries[RID].update(reuse)
                write_inventory(self.stage, entries)
                self.publish()
                diagnostic = self.resolve(hosted_only=True, code=22, FIXTURE_HOSTED="true")
                self.assertIn("-f native-library=true", diagnostic)
                self.resolve_local_pack(code=22)
                qualification = self.temp / "gpu-qualification.json"
                suite = ("--single-rid", "--gpu-suite-rid", RID, "--gpu-suite-qualification", str(qualification))
                self.resolve(*suite, hosted_only=True, code=0 if "taken_over" in reuse else 22, FIXTURE_HOSTED="true")
                self.resolve(*suite, "--allow-reused-objects", hosted_only=True, FIXTURE_HOSTED="true")
                self.assertEqual(json.loads(qualification.read_text())["reused_objects"], reuse.get("reused_objects"))

    def test_a_windows_library_with_reused_objects_reaches_no_release_and_no_feed(self):
        entries = read_inventory(self.stage)
        entries["win-x64"]["reused_objects"] = 3
        write_inventory(self.stage, entries)
        self.publish()
        self.assertIn("-f native-library=true", self.resolve(hosted_only=True, code=22, FIXTURE_HOSTED="true"))
        self.resolve_local_pack(code=22)

    def test_only_a_single_rid_gpu_stage_passes_beside_reused_objects_of_another_platform(self):
        entries = read_inventory(self.stage)
        entries[RID]["reused_objects"] = 5
        write_inventory(self.stage, entries)
        self.publish()
        suite = ("--gpu-suite-rid", "osx-arm64", "--gpu-suite-qualification", str(self.temp / "qualification.json"),
                 "--allow-reused-objects")
        # A four-platform stage can be packed, so it takes no reused object from any of them.
        self.resolve(*suite, hosted_only=True, code=22, FIXTURE_HOSTED="true")
        self.resolve("--single-rid", *suite, hosted_only=True, FIXTURE_HOSTED="true")

    def test_the_metal_candidate_stage_resolves_beside_reused_linux_objects(self):
        entries = read_inventory(self.stage)
        entries[RID]["reused_objects"] = 5
        write_inventory(self.stage, entries)
        self.publish()
        workflow = (ROOT / ".github/workflows/cross-platform-gpu.yml").read_text()
        job = workflow.split("\n  metal-stage:\n", 1)[1]
        step = job.split("      - name: Resolve the matching Product CI stage\n", 1)[1].split("\n      - ", 1)[0]
        command = textwrap.dedent(step.split("        run: |\n", 1)[1])
        runner = self.temp / "metal-runner"
        runner.mkdir()
        result = subprocess.run(["bash", "-e", "-c", command], cwd=self.repo, capture_output=True, text=True,
                                env={**self.env, "FIXTURE_HOSTED": "true", "RUNNER_TEMP": str(runner),
                                     "EARLY_LIBRARY": "false", "GITHUB_OUTPUT": str(runner / "output")})
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertTrue((runner / "metal-suite-native/libkhaoz_native.dylib").is_file())

    def test_packed_gpu_options_refuse_reused_objects(self):
        qualification = self.temp / "qualification.json"
        suite = ("--single-rid", "--gpu-suite-rid", "osx-arm64", "--gpu-suite-qualification", str(qualification))
        for packed in (("--gpu-suite-package", str(self.temp / "native.nupkg")),
                       ("--gpu-suite-product-run", "42", "main")):
            with self.subTest(packed=packed[0]):
                self.resolve(*suite, *packed, "--allow-reused-objects", hosted_only=True, code=2)
                self.assertFalse(qualification.exists())

        commit = self.commit_native("scripts/check-native-package.py",
                                    (ROOT / "native/scripts/check-native-package.py").read_text())
        package = self.temp / "KhaozEngine.Native.1.0.0.nupkg"
        for reused in ("osx-arm64", RID, "win-x64", None):
            with self.subTest(reused=reused):
                stage = self.temp / f"packed {reused}"
                fixtures["write_stage"](self.repo, stage)
                entries = read_inventory(stage)
                if reused:
                    entries[reused]["reused_objects"] = 5
                write_inventory(stage, entries)
                self.add_package(self.publish(stage=stage, commit=commit)["Package: native"], stage, package.name)
                self.resolve(*suite, "--gpu-suite-package", str(package), hosted_only=True, code=22 if reused else 0,
                             FIXTURE_HOSTED="true", FIXTURE_COMMIT=commit)
                self.assertEqual([not reused] * 2, [qualification.exists(), package.exists()])

    def test_a_miss_names_a_ref_that_can_be_dispatched(self):
        self.git("switch", "-qc", "feature/local")
        for case, expected, environment in (
            ("a checkout", "feature/local", {}),
            ("a run on a branch", "feature/run", {"GITHUB_REF_NAME": "feature/run"}),
            ("a release", "v1.2.3", {"GITHUB_REF_NAME": "v1.2.3"}),
            ("a pull request", "feature/head", {"GITHUB_REF_NAME": "12/merge", "GITHUB_HEAD_REF": "feature/head"}),
            ("a name the shell would run", "a$(id)", {"GITHUB_REF_NAME": "a$(id)"}),
        ):
            with self.subTest(case):
                if environment:
                    environment["GITHUB_ACTIONS"] = "true"
                hint = self.resolve(hosted_only=True, code=22, **{"GITHUB_HEAD_REF": "", **environment})
                commands = [line[line.index("gh workflow run"):] for line in hint.splitlines() if "gh workflow run" in line]
                called = subprocess.check_output(["bash", "-c", "\n".join(
                    ['gh() { while [ "$1" != --ref ]; do shift; done; printf "%s\\n" "$2"; }', *commands])], text=True)
                self.assertEqual({expected}, set(called.splitlines()))

    def test_existing_full_stage_cache_supplies_host_rid(self):
        cache = self.temp / "cache/khaozengine/native-stage" / self.source
        shutil.copytree(self.stage, cache)
        self.assertEqual(self.resolve(), cache / "lib" / RID)

    def test_hosted_lookup_fills_host_cache_before_local_build(self):
        self.toolchain()
        self.publish()
        path = self.resolve("--allow-local-build", FIXTURE_HOSTED="true")
        self.assertEqual(path, self.resolve())
        self.assertEqual((path / "libkhaoz_native.so").read_bytes(), (self.stage / library_path(RID)).read_bytes())
        self.assertFalse((self.temp / "cache/khaozengine/native-host").exists())

    def merge_pull_request_head(self):
        head = self.commit_native("input.txt", "Pull request native inputs")
        self.git("switch", "--detach", "-q", self.commit)
        base = self.commit_native("base.txt", "Newer base native inputs")
        self.git("merge", "-q", "--no-ff", "-m", "Merge pull request", head)
        return head, base

    def publish_other_native_tree(self, *runs):
        head = self.commit_native("input.txt", "Different committed native inputs")
        other_stage = self.temp / "other stage"
        fixtures["write_stage"](self.repo, other_stage)
        self.git("switch", "--detach", "-q", self.commit)
        jobs = {job for run in runs for job in self.publish(run_id=run, commit=head, stage=other_stage).values()}
        return {str(run): head for run in runs}, jobs

    def test_hosted_lookup_skips_newer_runs_with_a_different_native_tree(self):
        heads, jobs = self.publish_other_native_tree(43, 44, 45)
        self.publish()
        skipped_endpoints = tuple(f"actions/runs/{run}" for run in heads) + tuple(
            endpoint for job in jobs for endpoint in (f"actions/jobs/{job}/", f"actions/artifacts/{job + 100}/")
        )
        request_log = self.hosted / "requests"
        for hosted_only in (False, True):
            with self.subTest(hosted_only=hosted_only):
                request_log.write_text("")
                path = self.resolve(hosted_only=hosted_only, FIXTURE_HOSTED="true", FIXTURE_RUNS="[42,43,44,45]",
                                    FIXTURE_HEADS=json.dumps(heads))
                library = path / (library_path(RID) if hosted_only else LIBRARIES[RID])
                self.assertEqual(library.read_bytes(), (self.stage / library_path(RID)).read_bytes())
                requests = request_log.read_text().splitlines()
                self.assertIn("actions/runs/42", requests)
                self.assertEqual([endpoint for endpoint in requests if endpoint.startswith(skipped_endpoints)], [])

    def test_hosted_miss_requests_no_producers_for_other_native_trees(self):
        heads, _ = self.publish_other_native_tree(43, 44, 45)
        request_log = self.hosted / "requests"
        for hosted_only in (False, True):
            with self.subTest(hosted_only=hosted_only):
                request_log.write_text("")
                self.resolve(hosted_only=hosted_only, code=22, FIXTURE_HOSTED="true", FIXTURE_RUNS="[43,44,45]",
                             FIXTURE_HEADS=json.dumps(heads))
                requests = request_log.read_text().splitlines()
                self.assertIn("run list", requests)
                self.assertEqual([endpoint for endpoint in requests if endpoint.startswith("actions/")], [])

    def test_hosted_lookup_uses_a_pull_request_producer_merged_into_the_checkout(self):
        head, _ = self.merge_pull_request_head()
        merge = self.git("rev-parse", "HEAD")
        merged_stage = self.temp / "merged stage"
        fixtures["write_stage"](self.repo, merged_stage)
        self.publish(run_id=43, commit=head, checkout=merge, event="pull_request", stage=merged_stage)
        for hosted_only in (False, True):
            with self.subTest(hosted_only=hosted_only):
                path = self.resolve(hosted_only=hosted_only, FIXTURE_HOSTED="true", FIXTURE_RUNS="[43]",
                                    FIXTURE_HEADS=json.dumps({"43": head}),
                                    FIXTURE_EVENTS=json.dumps({"43": "pull_request"}))
                library = path / (library_path(RID) if hosted_only else LIBRARIES[RID])
                self.assertEqual(library.read_bytes(), (merged_stage / library_path(RID)).read_bytes())

    def test_hosted_lookup_uses_a_separate_github_merge(self):
        for base_is_known in (True, False):
            with self.subTest(base_is_known=base_is_known):
                self.git("switch", "--detach", "-q", self.commit)
                head, base = self.merge_pull_request_head()
                merge = self.git("rev-parse", "HEAD")
                stage = self.temp / f"github stage {base_is_known}"
                fixtures["write_stage"](self.repo, stage)
                self.git("switch", "--detach", "-q", base)
                self.git("restore", f"--source={merge}", "--staged", "--worktree", "native")
                self.git("commit", "-qm", "Apply matching native inputs without a merge")
                self.git("remote", "set-url" if not base_is_known else "add", "origin",
                         "https://github.com/APKiwiOrg/KhaozEngine.git")
                self.git("update-ref", "refs/remotes/origin/physics", head)
                if base_is_known:
                    self.git("update-ref", "refs/remotes/origin/main", base)
                else:
                    self.git("update-ref", "-d", "refs/remotes/origin/main")
                run = 43 if base_is_known else 44
                self.publish(run_id=run, commit=head, checkout=merge, event="pull_request", stage=stage)
                path = self.resolve(hosted_only=True, FIXTURE_HOSTED="true", FIXTURE_RUNS=json.dumps([run]),
                                    FIXTURE_HEADS=json.dumps({str(run): head}),
                                    FIXTURE_EVENTS=json.dumps({str(run): "pull_request"}))
                self.assertEqual(read_inventory(path), read_inventory(stage))

    def test_merge_prediction_uses_native_trees_without_blobs(self):
        managed = self.repo / "managed.txt"
        common = "first\nsecond\nthird\nfourth\nfifth\nsixth\nlast\n"
        managed.write_text(common)
        self.git("add", "managed.txt")
        self.git("commit", "-qm", "Common inputs")
        ancestor = self.git("rev-parse", "HEAD")

        def tip(label, managed_text, changes_native):
            self.git("switch", "--detach", "-q", ancestor)
            managed.write_text(managed_text)
            self.git("add", "managed.txt")
            self.git("commit", "-qm", label)
            if changes_native:
                self.commit_native(f"{label}.txt", label)
            commit = self.git("rev-parse", "HEAD")
            self.git("update-ref", f"refs/heads/{label}", commit)
            return commit

        base = tip("main-side", common.replace("first", "base first"), True)
        head = tip("pr-side", common.replace("last", "head last"), True)
        base_managed = tip("managed-base", common.replace("first", "managed first"), False)
        head_managed = tip("managed-head", common.replace("last", "managed last"), False)
        clone = self.temp / "blobless"
        self.git("config", "uploadpack.allowFilter", "true")
        self.git("clone", "-q", "--filter=blob:none", "--no-checkout", self.repo.as_uri(), str(clone))
        self.git("-C", str(clone), "remote", "remove", "origin")
        managed_blob = self.git("rev-parse", f"{head_managed}:managed.txt")
        absent = subprocess.run(["git", "-C", str(clone), "cat-file", "-e", managed_blob], capture_output=True)
        self.assertNotEqual(absent.returncode, 0)

        predict = runpy.run_path(str(self.repo / "scripts/resolve-native-stage.py"))["predicted_native_tree"]
        for base_sha, head_sha, native_owner in ((base, head_managed, base), (base_managed, head, head)):
            with self.subTest(native_owner=native_owner):
                self.assertEqual(predict(base_sha, head_sha, clone / "native"),
                                 self.git("rev-parse", f"{native_owner}:native"))
        self.assertIsNone(predict(base, head, self.repo / "native"))

    def test_hosted_miss_requests_no_pull_request_producers_for_other_merge_trees(self):
        head, base = self.merge_pull_request_head()
        self.commit_native("input.txt", "Later native inputs")
        heads = {"43": head, "44": base, "45": self.commit}
        for run, commit in heads.items():
            self.publish(run_id=int(run), commit=commit, event="pull_request")
        request_log = self.hosted / "requests"
        for hosted_only in (False, True):
            with self.subTest(hosted_only=hosted_only):
                request_log.write_text("")
                self.resolve(hosted_only=hosted_only, code=22, FIXTURE_HOSTED="true", FIXTURE_RUNS="[43,44,45]",
                             FIXTURE_HEADS=json.dumps(heads),
                             FIXTURE_EVENTS=json.dumps(dict.fromkeys(heads, "pull_request")))
                requests = request_log.read_text().splitlines()
                self.assertIn("run list", requests)
                self.assertEqual([endpoint for endpoint in requests if endpoint.startswith("actions/")], [])

    def test_hosted_lookup_refuses_an_unbound_archive_even_with_matching_named_artifacts(self):
        self.publish(substituted=True)
        self.resolve(FIXTURE_HOSTED="true", FIXTURE_NAMED="true", code=22)

    def test_retained_receipt_names_the_verified_rid_upload(self):
        job = self.publish()[f"Build: native-{RID}"]
        artifact = job + 100
        receipt = self.temp / "qualification.json"
        path = self.resolve("--physics-qualification", str(receipt), FIXTURE_HOSTED="true")
        qualification = json.loads(receipt.read_text())
        self.assertEqual(qualification["sha256"], sha256(path / LIBRARIES[RID]))
        archive = sha256(self.hosted / f"actions_artifacts_{artifact}_zip")
        self.assertEqual(qualification["producer"], dict(
            repository="APKiwiOrg/KhaozEngine", workflow="product-ci.yml", run=42, attempt=1,
            job=job, artifact=artifact, archive_sha256=archive,
            rid_artifacts={f"khaoz-native-stage-{RID}": dict(id=artifact, sha256=archive)},
        ))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2145 https://github.com/APKiwiOrg/KhaozEngine/issues/1910
    def test_landing_stage_attests_the_exact_landing_head(self):
        payloads = {"merge_group": {"action": "checks_requested", "merge_group": {"head_sha": self.commit}},
                    "push": {"ref": "refs/heads/main", "after": self.commit}}
        for event_name, payload in payloads.items():
            job_id = self.publish(event=event_name)[f"Build: native-{RID}"]
            run = self.hosted / "actions_runs_42_attempts_1"
            event = self.temp / f"{event_name}.json"
            event.write_text(json.dumps(payload))
            for name, patch, status in (("matching", {}, 0), ("different head", {"head_sha": "a" * 40}, 21),
                                        ("other event", {"event": "pull_request"}, 21)):
                with self.subTest(event=event_name, name=name):
                    run.write_text(json.dumps({**json.loads(run.read_text()), "head_sha": self.commit,
                                               "event": event_name, **patch}))
                    stage = self.temp / f"{event_name} {name}"
                    receipt = stage.with_suffix(".json")
                    self.resolve("--current-physics-stage", str(stage), "--physics-qualification", str(receipt),
                                 GITHUB_RUN_ID="42", GITHUB_RUN_ATTEMPT="1", GITHUB_EVENT_PATH=str(event),
                                 code=status)
                    if status == 0:
                        self.assertEqual(json.loads(receipt.read_text())["producer"]["job"], job_id)
                    else:
                        self.assertFalse(receipt.exists())

    def test_recorded_stage_rereads_a_briefly_incomplete_job_listing(self):
        job_id = self.publish()[f"Build: native-{RID}"]
        listing = self.hosted / "actions_runs_42_attempts_1_jobs?per_page=100"
        complete = json.loads(listing.read_text())
        counted_early = json.dumps({**complete, "total_count": complete["total_count"] + 1})
        event = self.temp / "event.json"
        event.write_text(json.dumps({"ref": "refs/heads/main", "after": self.commit}))
        for case, early_reads, status in (("complete at once", 0, 0), ("counted early twice", 2, 0),
                                          ("never complete", 9, 21)):
            with self.subTest(case=case):
                for stale in self.hosted.glob("*.read*"):
                    stale.unlink()
                (self.hosted / ("reads-" + listing.name)).unlink(missing_ok=True)
                for index in range(early_reads):
                    (self.hosted / f"{listing.name}.read{index}").write_text(counted_early)
                stage = self.temp / case
                receipt = stage.with_suffix(".json")
                self.resolve("--current-physics-stage", str(stage), "--physics-qualification", str(receipt),
                             GITHUB_RUN_ID="42", GITHUB_RUN_ATTEMPT="1", GITHUB_EVENT_PATH=str(event), code=status)
                if status == 0:
                    self.assertEqual(json.loads(receipt.read_text())["producer"]["job"], job_id)
                else:
                    self.assertFalse(receipt.exists())

    def test_recorded_stage_reads_every_page_of_a_long_job_listing(self):
        job_id = self.publish()[f"Build: native-{RID}"]
        listing = self.hosted / "actions_runs_42_attempts_1_jobs?per_page=100"
        found = json.loads(listing.read_text())["jobs"]
        others = [{**found[0], "id": 9000 + number, "name": f"Other {number}"} for number in range(150)]
        event = self.temp / "event.json"
        event.write_text(json.dumps({"ref": "refs/heads/main", "after": self.commit}))
        second = self.hosted / (listing.name + "&page=2")
        listing.write_text(json.dumps(dict(total_count=150 + len(found), jobs=others[:100])))
        for case, rest, total, status in (
                ("on the second page", others[100:] + found, 150 + len(found), 0),
                ("repeated instead of listed", others[100:] + others[:len(found)], 150 + len(found), 21),
                ("the count falls with a job", others[101:] + found, 149 + len(found), 21)):
            with self.subTest(case=case):
                second.write_text(json.dumps(dict(total_count=total, jobs=rest)))
                stage = self.temp / case
                receipt = stage.with_suffix(".json")
                self.resolve("--current-physics-stage", str(stage), "--physics-qualification", str(receipt),
                             GITHUB_RUN_ID="42", GITHUB_RUN_ATTEMPT="1", GITHUB_EVENT_PATH=str(event), code=status)
                self.assertEqual(status == 0, receipt.exists())
                if status == 0:
                    self.assertEqual(json.loads(receipt.read_text())["producer"]["job"], job_id)

    def test_partial_retry_uses_only_the_same_runs_latest_rid_producer(self):
        job_id = self.publish()[f"Build: native-{RID}"]
        original = json.loads((self.hosted / "actions_runs_42_attempts_1").read_text())
        retry = {**original, "run_attempt": 2, "event": "pull_request", "status": "in_progress"}
        (self.hosted / "actions_runs_42_attempts_2").write_text(json.dumps(retry))
        event = self.temp / "event.json"
        event.write_text(json.dumps({"pull_request": {"head": {"sha": self.commit}}}))
        job = dict(id=job_id + 1, run_id=42, run_attempt=2, head_sha=self.commit,
                   name=f"Build: native-{RID}", status="completed", conclusion="failure")
        listing = self.hosted / "actions_runs_42_attempts_2_jobs?per_page=100"
        for case, jobs, status in (
            ("inherited", [], 0),
            ("replacement failed", [job], 21),
            ("foreign run", [{**job, "run_id": 43, "conclusion": "success"}], 21),
        ):
            with self.subTest(case=case):
                listing.write_text(json.dumps(dict(total_count=len(jobs), jobs=jobs)))
                stage = self.temp / case
                receipt = stage.with_suffix(".json")
                self.resolve("--current-physics-stage", str(stage), "--physics-qualification", str(receipt),
                             GITHUB_RUN_ID="42", GITHUB_RUN_ATTEMPT="2", GITHUB_EVENT_PATH=str(event), code=status)
                if status == 0:
                    self.assertEqual(json.loads(receipt.read_text())["producer"]["attempt"], 1)
                else:
                    self.assertFalse(receipt.exists())

    def test_expired_stage_on_retry_qualifies_another_producer_or_refuses(self):
        job = self.publish(run_id=42)[f"Build: native-{RID}"]
        fallback = self.publish(run_id=41)[f"Build: native-{RID}"]
        fallback_archive = sha256(self.hosted / f"actions_artifacts_{fallback + 100}_zip")
        expected_producer = dict(
            repository="APKiwiOrg/KhaozEngine", workflow="product-ci.yml", run=41, attempt=1,
            job=fallback, artifact=fallback + 100, archive_sha256=fallback_archive,
            rid_artifacts={f"khaoz-native-stage-{RID}": dict(id=fallback + 100, sha256=fallback_archive)},
        )
        qualified = self.temp / "hosted-qualification.json"
        self.resolve("--physics-qualification", str(qualified), FIXTURE_HOSTED="true", FIXTURE_RUNS="[41]")
        qualification_id = 999
        qualification = self.hosted / f"actions_artifacts_{qualification_id}_zip"
        with ZipFile(qualification, "w") as archive:
            archive.write(qualified, f"{RID}.json")

        original = json.loads((self.hosted / "actions_runs_42_attempts_1").read_text())
        retry = {**original, "run_attempt": 2, "event": "pull_request", "status": "in_progress"}
        (self.hosted / "actions_runs_42_attempts_2").write_text(json.dumps(retry))
        (self.hosted / "actions_runs_42_attempts_2_jobs?per_page=100").write_text('{"total_count":0,"jobs":[]}')
        event = self.temp / "event.json"
        event.write_text(json.dumps({"pull_request": {"head": {"sha": self.commit}}}))
        retained = self.hosted / "actions_runs_42_attempts_1_jobs?per_page=100"
        current_jobs = retained.read_text()
        log = self.hosted / f"actions_jobs_{job}_logs"
        current_log = log.read_text()
        recorded_artifact = job + 100
        environment = dict(GITHUB_RUN_ID="42", GITHUB_RUN_ATTEMPT="2", GITHUB_EVENT_PATH=str(event),
                           FIXTURE_RUNS="[41]")
        for source in ("current", "retained"):
            if source == "retained":
                scope_job = next(row for row in json.loads(current_jobs)["jobs"] if row["id"] == job)
                scope_job["name"] = "Scope"
                scope_job["steps"].append({**scope_job["steps"][-1], "number": 5})
                retained.write_text(json.dumps(dict(total_count=1, jobs=[scope_job])))
                name = "physics-retained-stage-qualification"
                rows = [f"##[group]{UPLOAD}", f"  name: {name}", "##[endgroup]",
                        f"SHA256 digest of uploaded artifact is {sha256(qualification)}",
                        f"Artifact {name} has been successfully uploaded! Final size is "
                        f"{qualification.stat().st_size} bytes. Artifact ID is {qualification_id}"]
                log.write_text(current_log.replace(f"khaoz-native-stage-{RID}", f"physics-retained-stage-{RID}")
                               + "".join(f"2026-01-01T00:00:00Z {row}\n" for row in rows))
                stage = self.temp / "retained-available"
                copied = stage.with_suffix(".json")
                self.assertEqual(self.resolve("--retained-physics-stage", str(stage), "--physics-qualification",
                                              str(copied), **environment), stage / "lib" / RID)
                self.assertEqual(json.loads(copied.read_text()), json.loads(qualified.read_text()))
            expired = [(recorded_artifact, True), (recorded_artifact, False)]
            if source == "retained":
                expired.append((qualification_id, True))
            for artifact, producer_available in expired:
                with self.subTest(source=source, artifact=artifact, producer_available=producer_available):
                    stage = self.temp / f"{source}-{artifact}-{producer_available}"
                    receipt = stage.with_suffix(".json")
                    result = self.resolve(f"--{source}-physics-stage", str(stage), "--physics-qualification", str(receipt),
                                          FIXTURE_HOSTED=str(producer_available).lower(), **environment,
                                          FIXTURE_FAILED_ENDPOINT=f"actions/artifacts/{artifact}/zip",
                                          FIXTURE_FAILURES="Gone (HTTP 410)" if artifact == recorded_artifact
                                          else "Not Found (HTTP 404)", code=0 if producer_available else 22)
                    if producer_available:
                        proof = json.loads(receipt.read_text())
                        self.assertEqual(proof["sha256"], sha256(result / LIBRARIES[RID]))
                        self.assertEqual(proof["producer"], expected_producer)
                        self.assertEqual(proof["recovered_from"], source)
                    else:
                        self.assertIn("No successful Product CI run has an available stage", result)
                        # Without the opt-in only a library from nothing serves, so the hint names the run that makes one.
                        self.assertIn("-f native-library=true", result)
                        self.assertFalse(receipt.exists())

    def test_hosted_lookup_stops_after_persistent_transient_error(self):
        rid = "osx-arm64"
        job = self.publish()[f"Build: native-{rid}"]
        self.publish(run_id=41)
        endpoint = f"actions/jobs/{job}/logs"
        diagnostic = self.resolve(rid=rid, code=26, FIXTURE_HOSTED="true", FIXTURE_RUNS="[42,41]",
                                  FIXTURE_FAILED_ENDPOINT=endpoint)
        self.assertIn(f"repos/APKiwiOrg/KhaozEngine/{endpoint}", diagnostic)
        self.assertNotIn("actions/runs/41", (self.hosted / "requests").read_text().splitlines())

    def test_hosted_lookup_retries_the_same_archive_after_two_502s(self):
        job = self.publish()[f"Build: native-{RID}"]
        self.publish(run_id=41)
        endpoint = f"actions/artifacts/{job + 100}/zip"
        path = self.resolve(FIXTURE_HOSTED="true", FIXTURE_RUNS="[42,41]", FIXTURE_FAILED_ENDPOINT=endpoint,
                            FIXTURE_FAILURES="Server Error (HTTP 502)|Server Error (HTTP 502)|")
        self.assertEqual((path / LIBRARIES[RID]).read_bytes(), (self.stage / library_path(RID)).read_bytes())
        self.assertNotIn("actions/runs/41", (self.hosted / "requests").read_text().splitlines())

    def test_hosted_lookup_stops_retrying_at_the_first_definite_answer(self):
        job = self.publish()[f"Build: native-{RID}"]
        endpoint = f"actions/jobs/{job}/logs"
        for refusal in ("Not Found (HTTP 404)", "Resource not accessible (HTTP 403)"):
            with self.subTest(refusal=refusal):
                (self.hosted / ("failures-" + endpoint.replace("/", "_"))).unlink(missing_ok=True)
                self.resolve(code=22, FIXTURE_HOSTED="true", FIXTURE_FAILED_ENDPOINT=endpoint,
                             FIXTURE_FAILURES=f"Server Error (HTTP 502)|{refusal}|")

    def test_run_listing_recovers_from_rate_limiting_and_a_dropped_connection(self):
        self.publish()
        path = self.resolve(FIXTURE_HOSTED="true", FIXTURE_FAILED_ENDPOINT="run list",
                            FIXTURE_FAILURES="Rate limit exceeded (HTTP 429)|read: connection reset by peer|")
        self.assertEqual((path / LIBRARIES[RID]).read_bytes(), (self.stage / library_path(RID)).read_bytes())
        self.assertGreaterEqual(sum(map(float, self.delays.read_text().splitlines())), 60)

    def test_hosted_lookup_honors_server_rate_limit_headers(self):
        job = self.publish()["Package: native"]
        endpoint = f"actions/artifacts/{job + 100}/zip"
        for error, wait in (("secondary rate limit (HTTP 403)\nRetry-After: 37\r\n", 37),
                            ("Forbidden (HTTP 403)\nX-RateLimit-Remaining: 0\r\nX-RateLimit-Reset: 1041\r\n", 41)):
            with self.subTest(error=error):
                self.delays.write_text("")
                (self.hosted / ("failures-" + endpoint.replace("/", "_"))).unlink(missing_ok=True)
                path = self.resolve(hosted_only=True, FIXTURE_HOSTED="true", FIXTURE_FAILED_ENDPOINT=endpoint,
                                    FIXTURE_FAILURES=error + "|")
                self.assertEqual(read_inventory(path), read_inventory(self.stage))
                self.assertEqual(sum(map(float, self.delays.read_text().splitlines())), wait)

    def test_retry_budget_includes_time_spent_retrying_other_endpoints(self):
        job = self.publish()["Package: native"]
        endpoint = f"actions/artifacts/{job + 100}/zip"
        log = f"actions/jobs/{job}/logs"
        errors = {log: ["Server Error (HTTP 502)", ""],
                  endpoint: ["secondary rate limit (HTTP 429)\nRetry-After: 130\r\n", ""]}
        diagnostic = self.resolve(code=26, FIXTURE_HOSTED="true", FIXTURE_ERRORS=json.dumps(errors),
                                  FIXTURE_RETRY_RUNTIME=json.dumps({log: 59}))
        self.assertIn(f"repos/APKiwiOrg/KhaozEngine/{endpoint}", diagnostic)
        self.assertIn("130s", diagnostic)
        self.assertLess(sum(map(float, self.delays.read_text().splitlines())), 130)

    def test_release_stage_exercises_immutable_lookup(self):
        self.publish()
        output = self.release_stage(code=0)
        inventory = read_inventory(Path(output.read_text().strip().split("=", 1)[1]))
        self.assertEqual(inventory, read_inventory(self.stage))

    def test_release_stage_refuses_an_unbound_archive(self):
        self.publish(substituted=True)
        self.assertFalse(self.release_stage(code=22, FIXTURE_NAMED="true").exists())

    def release_stage(self, *, code, **environment):
        workflow = (ROOT / ".github/workflows/ci.yml").read_text()
        step = workflow.split("      - name: Resolve verified four-RID native stage\n", 1)[1].split("\n      - ", 1)[0]
        command = textwrap.dedent(step.split("        run: |\n", 1)[1])
        output = self.temp / "release-env"
        result = subprocess.run(["bash", "-e", "-c", command], cwd=self.repo,
                                env={**self.env, "FIXTURE_HOSTED": "true", "GITHUB_ENV": str(output), **environment},
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, code, result.stderr)
        return output

    def test_headless_vulkan_workflow_qualifies_the_specified_product_dispatch(self):
        self.publish(event="workflow_dispatch", run_id=41, branch="qualification")
        self.publish(event="workflow_dispatch", branch="another-branch")
        result, qualification = self.headless_vulkan_stage(run_id=41)
        self.assertEqual(result.returncode, 0, result.stderr)
        receipt = json.loads(qualification.read_text())
        self.assertEqual(receipt["producer"]["run"], 41)
        self.assertEqual(receipt["producer"]["branch"], "qualification")
        self.assertEqual(receipt["producer_source"], receipt["consumer_source"])
        self.assertEqual(receipt["producer_source"]["commit"], self.commit)

    def test_headless_vulkan_workflow_refuses_a_producer_from_another_branch(self):
        self.publish(event="workflow_dispatch", run_id=41, branch="qualification")
        self.publish(event="workflow_dispatch", branch="another-branch")
        result, qualification = self.headless_vulkan_stage()
        self.assertEqual(result.returncode, 22, result.stderr)
        self.assertFalse(qualification.exists())

    def test_headless_vulkan_workflow_refuses_a_producer_from_an_older_checkout(self):
        self.publish(event="workflow_dispatch", branch="qualification")
        (self.repo / "managed.txt").write_text("Qualification checkout")
        self.git("add", "managed.txt")
        self.git("commit", "-qm", "Change managed inputs only")
        result, qualification = self.headless_vulkan_stage()
        self.assertEqual(result.returncode, 22, result.stderr)
        self.assertFalse(qualification.exists())

    def headless_vulkan_stage(self, *, run_id=42):
        workflow = (ROOT / ".github/workflows/vulkan-headless-qualification.yml").read_text()
        step = workflow.split("      - name: Authenticate the Product CI artifact\n", 1)[1].split("\n      - ", 1)[0]
        command = textwrap.dedent(step.split("        run: |\n", 1)[1])
        runner = self.temp / "headless-runner"
        runner.mkdir()
        result = subprocess.run(["bash", "-e", "-c", command], cwd=self.repo,
                                env={**self.env, "FIXTURE_HOSTED": "true", "FIXTURE_EVENTS": '{"42":"workflow_dispatch"}',
                                     "GITHUB_REF": "refs/heads/qualification", "PRODUCT_CI_RUN_ID": str(run_id),
                                     "RID": RID, "RUNNER_TEMP": str(runner)},
                                capture_output=True, text=True)
        return result, runner / "qualified/qualification.json"

    def test_hardware_run_takes_the_library_of_the_named_product_run_only(self):
        self.publish(run_id=41)
        self.publish()
        workflow = (ROOT / ".github/workflows/cpp-vulkan-prepare.yml").read_text()
        step = workflow.split("      - name: Resolve the native library of the Product CI run\n", 1)[1].split("\n\n", 1)[0]
        command = textwrap.dedent(step.split("        run: |\n", 1)[1])
        for run_id, code in ((41, 0), (40, 22)):
            with self.subTest(run_id=run_id):
                runner = self.temp / f"hardware-runner-{run_id}"
                runner.mkdir()
                result = subprocess.run(["bash", "-e", "-c", command], cwd=self.repo, capture_output=True, text=True,
                                        env={**self.env, "FIXTURE_HOSTED": "true", "FIXTURE_RUNS": "[42,41]", "RID": RID,
                                             "PYTHON": sys.executable, "RUNNER_OS": "Linux", "PRODUCT_RUN": str(run_id),
                                             "RUNNER_TEMP": str(runner), "GITHUB_ENV": str(runner / "env")})
                self.assertEqual(result.returncode, code, result.stderr)
                qualification = runner / "qualification.json"
                self.assertEqual(qualification.exists(), code == 0)
                if code == 0:
                    self.assertEqual(json.loads(qualification.read_text())["producer"]["run"], run_id)

    def test_window_system_workflow_resolves_the_verified_rid_part(self):
        inventory = read_inventory(self.stage)
        inventory[RID]["reused_objects"] = 3
        write_inventory(self.stage, inventory)
        self.publish(event="workflow_dispatch")
        output, runner = self.window_probe_stage()
        self.assertTrue(output.exists(), (runner / "profile-stage.txt").read_text())
        library = Path(output.read_text().strip().split("=", 1)[1]) / LIBRARIES[RID]
        qualification = json.loads((runner / "profile-stage.json").read_text())
        rid_artifact = f"khaoz-native-stage-{RID}"
        asset = qualification["producer"]["rid_artifacts"][rid_artifact]
        archive = self.hosted / f"actions_artifacts_{asset['id']}_zip"
        self.assertEqual(qualification["producer"]["rid_artifacts"], {rid_artifact: asset})
        self.assertEqual(asset["sha256"], sha256(archive))
        self.assertEqual(list(read_inventory(library.parents[2])), [RID])
        self.assertEqual(qualification["sha256"], sha256(library))
        self.assertEqual(qualification["reused_objects"], inventory[RID]["reused_objects"])
        self.assertEqual(qualification["consumer_source"]["commit"], self.commit)
        self.assertEqual(qualification["consumer_source"]["native_inputs"], self.source)

    def test_window_system_workflow_leaves_a_substituted_archive_unqualified(self):
        self.publish(substituted=True, event="workflow_dispatch")
        output, runner = self.window_probe_stage()
        self.assertFalse(output.exists())
        self.assertFalse((runner / "profile-stage.json").exists())

    def window_probe_stage(self):
        workflow = (ROOT / ".github/workflows/vulkan-window-system-probe.yml").read_text()
        step = workflow.split("      - name: Resolve the verified Product CI stage\n", 1)[1].split("\n      - ", 1)[0]
        command = textwrap.dedent(step.split("        run: |\n", 1)[1])
        runner = self.temp / "wsi-runner"
        runner.mkdir()
        output = self.temp / "wsi-output"
        result = subprocess.run(["bash", "-e", "-c", command], cwd=self.repo,
                                env={**self.env, "FIXTURE_HOSTED": "true", "FIXTURE_EVENTS": '{"42":"workflow_dispatch"}',
                                     "RUNNER_OS": "Linux", "WSI_RID": RID, "RUNNER_TEMP": str(runner),
                                     "GITHUB_OUTPUT": str(output)},
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        return output, runner

    def resolve_local_pack(self, code=0, **environment):
        result = subprocess.run([sys.executable, "-B", "scripts/resolve-native-stage.py"], cwd=self.repo,
                                env={**self.env, "FIXTURE_HOSTED": "true", **environment},
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, code, result.stderr)
        cache = Path(environment.get("XDG_CACHE_HOME", self.env["XDG_CACHE_HOME"])) / "khaozengine/native-stage" / self.source
        if code == 0:
            self.assertEqual(Path(result.stdout.strip()), cache)
            self.assertEqual(read_inventory(cache), read_inventory(self.stage))
        else:
            self.assertFalse(cache.exists())

    def test_local_pack_uses_the_producers_covered_by_the_successful_attempt(self):
        self.publish(event="schedule")
        run = self.hosted / "actions_runs_42"
        first = self.hosted / "actions_runs_42_attempts_1"
        first_jobs = self.hosted / "actions_runs_42_attempts_1_jobs?per_page=100"
        identity = json.loads(first.read_text())
        producers = json.loads(first_jobs.read_text())["jobs"]
        events = dict(FIXTURE_EVENTS='{"42":"schedule"}')
        self.resolve_local_pack(**events)

        def job(name, number, attempt, conclusion):
            return dict(id=number, run_id=42, run_attempt=attempt, head_sha=self.commit, name=name,
                        status="completed", conclusion=conclusion, steps=[])

        managed, world_data = f"Test: native-managed-{RID}", f"Test: native-worlddata-{RID}"
        omissions = [entry for entry in producers if entry["name"] != world_data]
        for name, others in (("absent", []), ("skipped", [job(world_data, 133, 1, "skipped")])):
            listing = [*omissions, *others]
            first_jobs.write_text(json.dumps(dict(total_count=len(listing), jobs=listing)))
            self.resolve_local_pack(code=22, XDG_CACHE_HOME=str(self.temp / name), FIXTURE_NAMED="true", **events)
        original_jobs = [*omissions, job(world_data, 133, 1, "failure"), job("Scope", 125, 1, "success"),
                         job(managed, 126, 1, "success"), job("CI passed", 127, 1, "failure")]
        first_jobs.write_text(json.dumps(dict(total_count=len(original_jobs), jobs=original_jobs)))
        red = json.dumps(dict(identity, conclusion="failure"))
        first.write_text(red)
        run.write_text(red)
        self.resolve_local_pack(code=22, XDG_CACHE_HOME=str(self.temp / "red"), FIXTURE_NAMED="true", **events)
        retry = json.dumps(dict(identity, run_attempt=2))
        run.write_text(retry)
        (self.hosted / "actions_runs_42_attempts_2").write_text(retry)
        retry_jobs = self.hosted / "actions_runs_42_attempts_2_jobs?per_page=100"
        verdict = job("CI passed", 108, 2, "success")

        # GitHub lists the jobs that did not run again under new IDs, and their logs name the first uploads.
        carried = [dict(producer, id=producer["id"] + 1000, run_attempt=2) for producer in producers]
        for producer in producers:
            if producer["name"].startswith("Test: "):
                continue
            shutil.copy(self.hosted / f"actions_jobs_{producer['id']}_logs",
                        self.hosted / f"actions_jobs_{producer['id'] + 1000}_logs")
        partial = [*carried, job("Scope", 1125, 2, "success"), job(managed, 1126, 2, "success"), verdict]
        retry_jobs.write_text(json.dumps(dict(total_count=len(partial), jobs=partial)))
        self.resolve_local_pack(XDG_CACHE_HOME=str(self.temp / "partial"), **events)

        reused = [job("Scope", 110, 2, "success"), job("Package: native", 111, 2, "skipped"),
                  job("Build: native-", 112, 2, "skipped"), verdict]
        retry_jobs.write_text(json.dumps(dict(total_count=len(reused), jobs=reused)))
        self.resolve_local_pack(code=22, XDG_CACHE_HOME=str(self.temp / "reused"), FIXTURE_NAMED="true", **events)

    def test_local_pack_refuses_an_unbound_archive_even_with_matching_named_artifacts(self):
        self.publish(substituted=True)
        self.resolve_local_pack(code=22, FIXTURE_NAMED="true")

    def test_local_fallback_after_hosted_miss_uses_separate_cache(self):
        self.toolchain()
        for rid, preset in (("linux-x64", "linux-x64"), ("linux-arm64", "linux-arm64"),
                            ("osx-arm64", "macos-arm64"), ("win-x64", "windows-x64")):
            with self.subTest(rid=rid):
                cache = self.temp / "cache/khaozengine/native-host" / self.source / rid
                self.assertEqual(self.resolve("--allow-local-build", rid=rid, FIXTURE_PRESET=preset), cache / "lib" / rid)
                self.assertEqual(self.resolve("--allow-local-build", rid=rid, FIXTURE_BUILD_REFUSED="1"), cache / "lib" / rid)
                self.resolve(rid=rid, code=22)

    def incremental_cache(self):
        scripts = ROOT / "scripts"
        module = scripts / "native_incremental_stage.py"
        if module.exists():
            shutil.copy2(module, self.repo / "scripts")
            shutil.copytree(scripts / "native_gate", self.repo / "scripts/native_gate",
                            ignore=shutil.ignore_patterns("__pycache__"))
        native = self.repo / "native"
        presets = native / "CMakePresets.json"
        entries = json.loads(presets.read_text())
        entries["configurePresets"].append({"name": f"{RID}-dev"})
        presets.write_text(json.dumps(entries))
        self.git("add", "native")
        self.git("commit", "-qm", "Provide a development preset")
        self.env["FIXTURE_HOST_RID"] = RID

        tree = self.git("rev-parse", "HEAD:native")
        original = self.temp / "cache/khaozengine/native-host" / tree / f"{RID}-gate-build"
        library = original / library_path(RID)
        library.parent.mkdir(parents=True)
        shutil.copyfile(self.part / library_path(RID), library)
        (original / "incremental-build.json").write_text(json.dumps(dict(
            native_inputs=tree, rid=RID, preset=f"{RID}-dev", domains=fixtures["shipping_domains"](self.repo),
            abi=abi_version(native), library_sha256=sha256(library), incremental=True,
        )))
        return original

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_incremental_cache_requires_both_local_flags(self):
        stage = self.incremental_cache()
        self.assertEqual(self.resolve(*LOCAL_INCREMENTAL), stage / "lib" / RID)
        self.toolchain()
        qualified = self.resolve("--allow-local-build")
        self.assertNotEqual(qualified, stage / "lib" / RID)
        self.resolve("--allow-reused-objects", code=22)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_incremental_cache_refuses_a_stage_copied_from_another_native_tree(self):
        stage = self.incremental_cache()
        self.assertEqual(self.resolve(*LOCAL_INCREMENTAL), stage / "lib" / RID)
        self.commit_native("input.txt", "New native inputs")
        tree = self.git("rev-parse", "HEAD:native")
        shutil.copytree(stage, stage.parent.parent / tree / stage.name)
        self.resolve(*LOCAL_INCREMENTAL, code=21)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_incremental_cache_cannot_supply_hosted_or_pack_stages(self):
        stage = self.incremental_cache()
        self.assertEqual(self.resolve(*LOCAL_INCREMENTAL), stage / "lib" / RID)
        self.resolve(*LOCAL_INCREMENTAL, GITHUB_ACTIONS="true", code=22)
        qualified = self.resolve(*LOCAL_INCREMENTAL, "--allow-ci-build", GITHUB_ACTIONS="true")
        self.assertNotEqual(qualified, stage / "lib" / RID)
        self.resolve(hosted_only=True, code=22)
        self.resolve_local_pack(code=21, KHAOZ_NATIVE_STAGE=str(stage), FIXTURE_HOSTED="false")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_incremental_cache_requires_clean_native_inputs(self):
        stage = self.incremental_cache()
        self.assertEqual(self.resolve(*LOCAL_INCREMENTAL), stage / "lib" / RID)
        native = self.repo / "native"
        tracked = native / "areas.txt"
        original = tracked.read_text()
        tracked.write_text(original + "\n")
        self.resolve(*LOCAL_INCREMENTAL, code=21)
        tracked.write_text(original)
        if os.name == "posix":
            self.assertEqual(self.resolve(*LOCAL_INCREMENTAL), stage / "lib" / RID)
            before = tracked.stat()
            self.git("update-index", "--assume-unchanged", "native/areas.txt")
            tracked.write_text(original.replace("animation render", "animatioo render", 1))
            os.utime(tracked, ns=(before.st_atime_ns, before.st_mtime_ns))
            self.resolve(*LOCAL_INCREMENTAL, code=21)
            tracked.write_text(original)
            self.git("update-index", "--no-assume-unchanged", "native/areas.txt")
            mode = tracked.stat().st_mode
            tracked.chmod(mode | 0o111)
            self.resolve(*LOCAL_INCREMENTAL, code=21)
            tracked.chmod(mode)
        (native / "untracked.cpp").touch()
        self.resolve(*LOCAL_INCREMENTAL, code=21)

    def test_world_data_fallback_cannot_reuse_a_physics_only_stage(self):
        self.toolchain()
        physics = self.resolve("--allow-local-build")
        world_data = self.resolve("--allow-local-build", "--world-data", FIXTURE_DOMAINS="physics;worlddata")
        self.assertNotEqual(physics, world_data)
        self.assertEqual(self.resolve("--allow-local-build", "--world-data", FIXTURE_BUILD_REFUSED="1"), world_data)
        self.assertEqual(self.resolve("--allow-local-build", FIXTURE_BUILD_REFUSED="1"), physics)

    def test_render_fallback_cannot_reuse_a_world_data_stage(self):
        self.toolchain()
        self.resolve("--allow-local-build", "--world-data", FIXTURE_DOMAINS="physics;worlddata")
        flags = ("--allow-local-build", "--world-data", "--render")
        library = self.resolve(*flags, FIXTURE_DOMAINS="gpu;physics;render;worlddata")
        self.assertEqual(library, self.temp / "cache/khaozengine/native-host" / self.source /
                         f"{RID}-worlddata-render" / "lib" / RID)
        self.assertEqual(self.resolve(*flags, FIXTURE_BUILD_REFUSED="1"), library)

    def test_only_a_builder_that_knows_library_only_gets_it(self):
        build_command = runpy.run_path(str(ROOT / "scripts/native_host_stage.py"))["host_build_command"]
        build_command.__globals__["require_tools"] = lambda rid: None
        recipe = {"shipping": {RID: {"preset": "fixture"}}}
        builder = self.temp / "older/scripts/build-qualified.py"
        builder.parent.mkdir(parents=True)
        for text, expected in (("", False), ("--library-only", True)):
            with self.subTest(text=text):
                builder.write_text(text)
                command = build_command(RID, recipe, builder.parents[1], self.temp, self.temp / "build", ["physics"], None)
                self.assertEqual("--library-only" in command, expected)

    def test_ci_world_data_can_qualify_its_host_on_a_retained_stage_miss(self):
        native_host = runpy.run_path(str(ROOT / "scripts/native_host_stage.py"))
        rid = native_host["host_rid"]()
        preset = native_host["read_recipe"]()["shipping"][rid]["preset"]
        settings = dict(rid=rid, GITHUB_ACTIONS="true", FIXTURE_PRESET=preset,
                        FIXTURE_DOMAINS="physics;worlddata")
        self.resolve("--world-data", "--allow-local-build", code=22, **settings)
        library = self.resolve("--world-data", "--allow-ci-build", **settings)
        self.assertEqual(library, self.temp / "cache/khaozengine/native-host" / self.source /
                         f"{rid}-worlddata" / "lib" / rid)

    def test_same_run_stage_requires_the_current_build_commit(self):
        path = self.part
        self.assertEqual(self.resolve("--same-run-stage", str(path)), path / "lib" / RID)
        self.git("commit", "--allow-empty", "-qm", "Managed-only change")
        self.assertEqual(self.resolve(KHAOZ_NATIVE_STAGE=str(path)), path / "lib" / RID)
        self.resolve("--same-run-stage", str(path), code=21)

    def test_separate_checkout_supplies_native_identity(self):
        tested = self.temp / "tested revision"
        shutil.copytree(self.repo, tested)
        (tested / "native/input.txt").write_text("A different committed native tree")
        self.git("-C", str(tested), "add", "native/input.txt")
        self.git("-C", str(tested), "commit", "-qm", "Change tested native inputs")
        stage = self.temp / "tested stage"
        fixtures["write_stage"](tested, stage)
        self.assertEqual(self.resolve("--checkout", str(tested), KHAOZ_NATIVE_STAGE=str(stage)),
                         stage / "lib" / RID)
        self.resolve("--checkout", str(tested), KHAOZ_NATIVE_STAGE=str(self.part), code=21)

    def test_invalid_explicit_stage_refuses_even_when_hosted_stage_exists(self):
        (self.part / library_path(RID)).write_bytes(b"altered")
        self.resolve(KHAOZ_NATIVE_STAGE=str(self.part), FIXTURE_HOSTED="true", code=21)

    def test_hosted_miss_has_no_local_fallback_without_opt_in(self):
        self.toolchain()
        self.resolve(code=22)

    def test_unsupported_rid(self):
        self.resolve(rid="linux-musl-x64", code=23)

    def test_missing_local_compiler(self):
        self.toolchain()
        self.resolve("--allow-local-build", CXX=str(self.binary / "missing"), code=24)

    def test_failed_local_qualification(self):
        self.toolchain()
        self.resolve("--allow-local-build", FIXTURE_BUILD_REFUSED="1", code=25)


class LocalStageOrder(unittest.TestCase):
    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_skips_hosted_lookup_only_for_a_warm_divergent_build(self):
        sys.path.insert(0, str(ROOT / "scripts"))
        self.addCleanup(sys.path.pop, 0)
        import native_host_stage as host
        import native_incremental_stage as staging

        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        tree, older = "a" * 40, "b" * 40
        source = {"native_inputs": tree}
        args = SimpleNamespace(rid=RID, checkout=None, allow_ci_build=False, allow_local_build=True,
                               allow_reused_objects=True, world_data=False, render=False, same_run_stage=None,
                               physics_qualification=None)
        preset = f"{RID}-dev"
        folder = root / f"native/out/build/{preset}"
        local, hosted_stage = root / "local", root / "hosted"
        hosted = (hosted_stage / library_path(RID)).parent
        self.enterContext(mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(root), "GITHUB_ACTIONS": "false"}))
        self.enterContext(mock.patch.multiple(host, NATIVE=root / "native", host_rid=lambda: RID,
                                              require_tools=lambda rid: None,
                                              subprocess=SimpleNamespace(check_output=lambda *args, **kwargs: "physics")))
        self.enterContext(mock.patch.multiple(staging, development_preset=lambda *args: preset,
                                              checked_source=lambda path: source,
                                              abi_version=lambda path: abi_version(ROOT / "native")))
        self.enterContext(mock.patch.object(staging.IncrementalStage, "build", return_value=local))

        for build, main, expected in (("cold", older, hosted), ("configured", older, hosted),
                                      ("warm", older, local), ("warm", tree, hosted), ("warm", None, hosted)):
            with self.subTest(build=build, main=main):
                if build != "cold":
                    folder.mkdir(parents=True, exist_ok=True)
                    (folder / "CMakeCache.txt").touch()
                    (folder / "build.ninja").touch()
                    (folder / ".ninja_log").write_text("# ninja log v7\n0\t20\t0\tworld.cpp.o\t1663719874c474b6\n")
                if build == "warm":
                    (folder / "world.cpp.o").touch()
                ref = SimpleNamespace(returncode=int(main is None), stdout=main or "")
                with mock.patch.object(staging, "subprocess", SimpleNamespace(run=lambda *args, **kwargs: ref)):
                    result = host.resolve_host(args, None, lambda *args, **kwargs: hosted_stage,
                                               FileNotFoundError, ConnectionError)
                self.assertEqual(result, expected)


def load_tests(loader, _tests, _pattern):
    return unittest.TestSuite([SideBySide(loader.loadTestsFromTestCase(ResolveHostTests)),
                               loader.loadTestsFromTestCase(LocalStageOrder)])


if __name__ == "__main__":
    unittest.main()
