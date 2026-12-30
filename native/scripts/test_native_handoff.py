#!/usr/bin/env python3
"""Exercise how a native stage and its package pass between jobs and consumers."""

from contextlib import contextmanager
import errno
import hashlib
from io import BytesIO
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

SCRIPTS = Path(__file__).resolve().parent
WORKFLOW = SCRIPTS.parents[1] / ".github/workflows/product-ci.yml"


class NativeHandoffTests(unittest.TestCase):
    def test_package_rejects_an_extra_managed_payload(self):
        from native_notices import NOTICE_FILE, TITLE
        check = runpy.run_path(str(SCRIPTS / "check-native-package.py"))["check"]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            package = root / "fixture.nupkg"
            def write_package(extra=None):
                with ZipFile(package, "w") as archive:
                    archive.writestr("KhaozEngine.Native.nuspec",
                        "<package><metadata><id>KhaozEngine.Native</id><version>1.2.3</version>"
                        "<readme>README.md</readme></metadata></package>")
                    for name in ("README.md", "lib/net10.0/KhaozEngine.Native.dll", "lib/net10.0/KhaozEngine.Native.xml"):
                        archive.writestr(name, b"fixture")
                    archive.writestr(NOTICE_FILE, TITLE)
                    archive.writestr("buildTransitive/KhaozEngine.Native.targets", b"fixture")
                    for rid, library in libraries.items():
                        archive.writestr(f"runtimes/{rid}/native/{library}", b"runtime")
                    if extra:
                        archive.writestr(extra, b"extra")
            from native_stage import LIBRARIES as libraries
            entries = {rid: {"library": {"size": 7, "sha256": hashlib.sha256(b"runtime").hexdigest()}}
                       for rid in libraries}
            (root / "inventory.json").write_text(json.dumps(entries))
            (root / NOTICE_FILE).write_text(TITLE)
            write_package()
            check(package, root, "1.2.3")
            for extra in ("ref/net10.0/Unlisted.dll", "/LiB/net10.0/Unlisted.dll", "%6cib/net10.0/Unlisted.dll",
                          "RUNTIMES/linux-x64/native/Unlisted.so", "/runtimes/linux-x64/native/Unlisted.so",
                          "./lib/net10.0/Unlisted.dll", "extra/../lib/net10.0/Unlisted.dll",
                          "extra//Unlisted.dll", "extra\\Unlisted.dll",
                          "lib./net10.0/Unlisted.dll", "extra/Unlisted.dll. "):
                with self.subTest(extra=extra), self.assertRaises(ValueError):
                    write_package(extra)
                    check(package, root, "1.2.3")

    def test_pr_stage_refuses_another_checkout_from_the_same_parents(self):
        self.check_hosted_pr_stage("other-checkout")

    def test_pr_stage_refuses_inventory_that_differs_from_the_logged_checkout_tree(self):
        for field in ("tree", "native_inputs"):
            with self.subTest(field=field):
                self.check_hosted_pr_stage(field)

    def test_pr_stage_refuses_incomplete_run_attempt_evidence(self):
        for changes in ({"job_attempt": 1}, {"checkout_seen": False}, {"head_is_parent": False}, {"fork": True}):
            with self.subTest(changes=changes):
                self.check_hosted_pr_stage(**changes)

    @staticmethod
    @contextmanager
    def pr_checkout_fixture(*, job_attempt=2, checkout_seen=True, head_is_parent=True, fork=False, stage_setup=None, event="pull_request"):
        resolver = runpy.run_path(str(SCRIPTS.parents[1] / "scripts/resolve-native-stage.py"))
        head, base, merge, tree, native, other, other_tree = (letter * 40 for letter in "abcdef0")
        checkout_sha = merge if event == "pull_request" else head
        source = {"commit": checkout_sha, "tree": tree, "native_inputs": native}
        newer = {"commit": other, "tree": other_tree, "native_inputs": native}
        run = {"event": event, "headSha": head, "databaseId": 12}
        attempt = {"event": event, "head_sha": head, "id": 12, "run_attempt": 2,
                   "path": ".github/workflows/product-ci.yml", "status": "completed", "conclusion": "success",
                   "pull_requests": [{"number": 8, "head": {"sha": head}, "base": {"sha": base}}],
                   "repository": {"id": 7, "full_name": "APKiwiOrg/KhaozEngine"},
                   "head_repository": {"id": 9 if fork else 7,
                                       "full_name": "fork/KhaozEngine" if fork else "APKiwiOrg/KhaozEngine"}}
        checkout = "Run actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1"
        setup = "Run actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68"
        job = {"id": 98, "run_id": 12, "run_attempt": job_attempt, "head_sha": head, "name": "Package: native",
               "status": "completed", "conclusion": "success",
               "steps": [{"number": 1, "name": "Set up job"},
                         {"number": 2, "name": checkout, "status": "completed", "conclusion": "success"},
                         {"number": 3, "name": setup}]}
        responses = {
            "actions/runs/12": attempt,
            "actions/runs/12/attempts/2": attempt,
            "actions/runs/12/attempts/2/jobs?per_page=100": {"total_count": 1, "jobs": [job]},
            "git/ref/pull/8/merge": {"object": {"type": "commit", "sha": other}},
        }
        git_log = "[command]/usr/bin/git log -1 --format=%H"
        log_rows = ["##[group]" + checkout, "##[endgroup]", "Syncing repository: APKiwiOrg/KhaozEngine"]
        if checkout_seen:
            log_rows.extend((git_log, checkout_sha))
        log_rows.extend(("##[group]" + setup, git_log, other if checkout_seen else merge))
        logs = {"actions/jobs/98/logs": "\n".join("2026-11-30T07:52:04.4712766Z " + row for row in log_rows)}
        parents = [base, head] if head_is_parent else [base, other]
        identities = {checkout_sha: (source, parents), other: (newer, [base, head])}
        hooks = {"checkout_identity": lambda commit, _native=None: identities[commit],
                 "github_object": responses.__getitem__,
                 "github_text": logs.__getitem__}
        hooks.update(stage_setup(run, source, newer, responses, logs, job))
        with patch.dict(resolver["hosted_stage"].__globals__, hooks):
            yield resolver, source

    def test_pr_stage_rejects_a_rid_upload_from_another_attempt(self):
        self.check_hosted_pr_stage("previous-attempt")

    def test_pr_stage_rejects_a_digest_mismatch_with_the_same_inventory(self):
        self.check_hosted_pr_stage("modified-archive")

    def test_pr_stage_skips_a_missing_upload_digest(self):
        self.check_hosted_pr_stage("missing-digest")

    def test_pr_stage_skips_a_log_with_an_upload_that_no_step_made(self):
        self.check_hosted_pr_stage("unlisted-upload")

    def test_a_full_disk_is_no_missing_stage(self):
        with self.assertRaises(OSError) as failure:
            self.check_hosted_pr_stage("full-disk", event="push")
        self.assertEqual(failure.exception.errno, errno.ENOSPC)

    def test_pr_stage_uses_each_exact_producer_archive_after_the_merge_ref_moves(self):
        self.check_hosted_pr_stage()

    def test_hosted_only_stage_rejects_a_named_upload_from_another_attempt(self):
        for event in ("push", "schedule", "workflow_dispatch"):
            with self.subTest(event=event):
                self.check_hosted_pr_stage("previous-attempt", event=event)

    def test_hosted_only_stage_uses_exact_producers_for_all_events(self):
        for event in ("push", "schedule", "workflow_dispatch"):
            with self.subTest(event=event):
                self.check_hosted_pr_stage(event=event)

    def test_hosted_only_stage_rejects_a_different_head_repository(self):
        self.check_hosted_pr_stage(event="push", fork=True)

    def check_hosted_pr_stage(self, fault=None, *, event="pull_request", **evidence):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)

            def setup(run, source, newer, responses, logs, package_job):
                inventory_source = newer if fault == "other-checkout" else source
                hooks = self.stub_pr_stage(root, fault, run, inventory_source, responses, logs, package_job)
                if fault in ("tree", "native_inputs"):
                    parents = [responses["actions/runs/12"]["pull_requests"][0]["base"]["sha"], run["headSha"]]
                    hooks["checkout_identity"] = lambda _commit, _native=None: ({**source, fault: "1" * 40}, parents)
                return hooks

            with self.pr_checkout_fixture(stage_setup=setup, event=event, **evidence) as (resolver, source):
                cache = root / "cache" / "stage"
                if fault or evidence:
                    with self.assertRaises(resolver["StageUnavailable"]):
                        resolver["hosted_stage"](cache, [], source)
                    self.assertFalse(cache.exists())
                else:
                    self.assertEqual(resolver["hosted_stage"](cache, [], source), cache)
                    self.assertTrue((cache / "inventory.json").is_file())

    @staticmethod
    def stub_pr_stage(root, fault, run, source, responses, logs, package_job):
        from native_stage import write_inventory
        from test_native_pack import fixture

        full = root / "fixture-stage"
        entries = fixture(full, domains=[])
        for entry in entries.values():
            entry["source"] = source
        package = root / "fixture-package"
        package.mkdir()
        write_inventory(package, entries)
        parts = root / "fixture-parts"
        producers = [("khaoz-native-package", package, package_job)]
        jobs = responses["actions/runs/12/attempts/2/jobs?per_page=100"]
        for index, (rid, entry) in enumerate(entries.items()):
            artifact = f"khaoz-native-stage-{rid}"
            part = parts / artifact
            part.mkdir(parents=True)
            for folder in ("lib", "symbols"):
                shutil.copytree(full / folder / rid, part / folder / rid)
            write_inventory(part, {rid: entry})
            job = {**package_job, "id": 120 + index, "name": f"Build: native-{rid}", "steps": []}
            if rid == "linux-arm64" and fault == "previous-attempt":
                job["run_attempt"] = 1
            jobs["jobs"].append(job)
            producers.append((artifact, part, job))
        jobs["jobs"].extend({**package_job, "id": 130 + index, "name": f"Test: native-worlddata-{rid}", "steps": []}
                            for index, rid in enumerate(("linux-x64", "linux-arm64", "win-x64")))
        jobs["total_count"] = len(jobs["jobs"])

        archive_bytes = {}
        upload = "Run actions/upload-artifact@043fb46d1a93c77aae656e7c1c64a875d1fc6a0a"
        stamp = "2026-11-30T07:52:04.4712766Z "
        for index, (name, directory, job) in enumerate(producers):
            buffer = BytesIO()
            with ZipFile(buffer, "w") as archive:
                for file in sorted(directory.rglob("*")):
                    if file.is_file():
                        archive.write(file, file.relative_to(directory))
            value = buffer.getvalue()
            artifact_id = 200 + index
            digest = hashlib.sha256(value).hexdigest()
            archive_bytes[artifact_id] = value
            job["steps"].append({"number": 10, "name": upload, "status": "completed", "conclusion": "success"})
            rows = []
            if name == "khaoz-native-stage-linux-x64":
                kept = "native-results-linux-x64"
                # The listing shows a named step by its name, and the log shows every upload by its action.
                for number, extra, step in ((7, "native-gpu-fixtures-linux-x64", upload), (8, kept, "Keep test results: " + kept),
                                            (9, "native-managed-fixtures-linux-x64", upload)):
                    if fault != "unlisted-upload" or extra != kept:
                        job["steps"].append({"number": number, "name": step, "status": "completed", "conclusion": "success"})
                    rows.extend(("##[group]" + upload, "with:", f"  name: {extra}", "##[endgroup]",
                                 "SHA256 digest of uploaded artifact is " + "a" * 64,
                                 f"Artifact {extra} has been successfully uploaded! Final size is 12 bytes. Artifact ID is 19{number}",
                                 "##[group]Run another native build step", "##[endgroup]"))
            rows.extend(("##[group]" + upload, "with:", f"  name: {name}", "##[endgroup]"))
            if fault != "missing-digest" or name != "khaoz-native-stage-linux-arm64":
                rows.append(f"SHA256 digest of uploaded artifact is {digest}")
            rows.append(f"Artifact {name} has been successfully uploaded! Final size is {len(value)} bytes. "
                        f"Artifact ID is {artifact_id}")
            log = f"actions/jobs/{job['id']}/logs"
            logs[log] = logs.get(log, "") + "\n" + "\n".join(stamp + row for row in rows)
            if fault == "modified-archive" and name == "khaoz-native-stage-linux-arm64":
                with ZipFile(buffer, "a") as archive:
                    archive.comment = b"different uploaded bytes with identical inventory"
                archive_bytes[artifact_id] = buffer.getvalue()

        def download_by_id(artifact_id, destination):
            if fault == "full-disk":
                raise OSError(errno.ENOSPC, os.strerror(errno.ENOSPC))
            destination.write_bytes(archive_bytes[artifact_id])

        return {"successful_runs": lambda: [run], "trusted_run": lambda _run, _native=None: True,
                "github_archive": download_by_id}

    def test_receipt_binds_package_bytes_and_checkout_identity(self):
        inspector = runpy.run_path(str(SCRIPTS / "check-native-package.py"))
        source = {"commit": "a" * 40, "tree": "b" * 40, "native_inputs": "c" * 40}
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            package = root / "KhaozEngine.Native.1.2.3.nupkg"
            receipt = root / "receipt.json"
            package.write_bytes(b"verified archive")
            inspector["write_receipt"](package, receipt, source)
            inspector["verify_receipt"](package, receipt, source)
            for field in ("commit", "tree", "native_inputs"):
                with self.subTest(field=field), self.assertRaises(ValueError):
                    inspector["verify_receipt"](package, receipt, {**source, field: "d" * 40})
            package.write_bytes(b"modified archive")
            with self.assertRaises(ValueError):
                inspector["verify_receipt"](package, receipt, source)

    def test_smoke_refuses_a_populated_cache_before_publish(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            cache = root / "cache"
            cache.mkdir()
            (cache / ".cache-entry").write_text("already restored")
            result = self.smoke(root, cache)
            self.assertEqual(result.returncode, 2, result.stdout)
            self.assertFalse((root / "publish.json").exists())

    def test_smoke_uses_its_config_and_clears_native_loader_overrides(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            result = self.smoke(root, root / "new-cache")
            self.assertEqual(result.returncode, 0, result.stdout)
            publish = json.loads((root / "publish.json").read_text())
            self.assertIn(f"-p:RestoreConfigFile={SCRIPTS.parent / 'smoke/nuget.config'}", publish["args"])
            self.assertEqual(publish["overrides"], {})
            self.assertEqual(json.loads((root / "launch.json").read_text())["overrides"], {})

    def test_lavapipe_refuses_a_bad_package_hash_before_install(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            result, _ = self.lavapipe(root, bad_hash=True)
            self.assertEqual(result.returncode, 1)
            self.assertFalse((root / "install.json").exists())
            self.assertEqual(list((root / "lavapipe-debs").glob("*.deb")), [])

    def test_lavapipe_refuses_corrupt_warm_cache_before_apt(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            result, _ = self.lavapipe(root, warm=True, bad_hash=True)
            self.assertEqual(result.returncode, 1)
            self.assertFalse((root / "apt-invoked").exists())
            self.assertFalse((root / "downloads").exists())

    def test_lavapipe_cache_hit_uses_no_downloads(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            result, expected = self.lavapipe(root, warm=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertFalse((root / "downloads").exists())
            self.assertEqual(json.loads((root / "install.json").read_text()), expected)

    def test_lavapipe_installs_exactly_the_verified_package_files(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            result, expected = self.lavapipe(root)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(json.loads((root / "install.json").read_text()), expected)
            self.assertEqual((root / "github-env").read_text().splitlines(),
                             [f"VK_DRIVER_FILES={root / 'lvp_icd.json'}", f"VK_LAYER_PATH={root}"])

    def test_lavapipe_keeps_the_matching_installed_loader(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            result, expected = self.lavapipe(root, warm=True, loader_matches=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(json.loads((root / "install.json").read_text()), expected)

    def test_native_gpu_workflow_restores_the_manifest_keyed_cache_before_install(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        for job in ("native-gpu-linux-x64", "native-gpu-faults-linux-x64", "native-gpu-sanitized-linux-x64"):
            with self.subTest(job):
                gpu = re.split(r"\n  [a-z0-9-]+:\n", workflow.split(f"\n  {job}:\n", 1)[1], maxsplit=1)[0]
                before, install, after = gpu.partition("      - name: Install pinned driver and validation layer")
                self.assertTrue(install)
                self.assertIn("path: ${{ runner.temp }}/lavapipe-debs", before)
                self.assertIn("hashFiles('native/scripts/lavapipe-packages.txt')", before)
                self.assertIn("run: sh native/scripts/ci-install-lavapipe.sh", after)

    def test_sync_validation_on_ubuntu_24_loads_the_pinned_layer(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        jobs = [(name, re.split(r"\n  [a-z0-9-]+:\n", workflow.split(f"\n  {name}:\n", 1)[1], maxsplit=1)[0])
                for name in ("native-gpu-linux-x64", "native-gpu-faults-linux-x64")]
        jobs.append(("sync", WORKFLOW.with_name("gpu-vulkan-sync.yml").read_text(encoding="utf-8")))
        for name, job in jobs:
            self.assertIn("ci_sync_validation_layer.py install", job)
            steps = [step for step in job.split("\n      - ") if "KE_VULKAN_VALIDATION: sync" in step]
            self.assertTrue(steps)
            for step in steps:
                with self.subTest(name, step=step.splitlines()[0]):
                    self.assertIn("VK_LAYER_PATH: ${{ env.SYNC_LAYER_PATH }}", step)
                    self.assertIn("ci_sync_validation_layer.py check", step)
        pin = runpy.run_path(str(SCRIPTS / "ci_sync_validation_layer.py"))
        prepare = WORKFLOW.with_name("cpp-vulkan-prepare.yml").read_text(encoding="utf-8")
        self.assertIn(f"VULKAN_SDK_URL: {pin['ARCHIVE']}", prepare)
        self.assertIn(f"VULKAN_SDK_SHA256: {pin['ARCHIVE_SHA256']}", prepare)

    @staticmethod
    def lavapipe(root, *, warm=False, bad_hash=False, loader_matches=False):
        rows = [line.split() for line in (SCRIPTS / "lavapipe-packages.txt").read_text().splitlines()
                if line and not line.startswith("#")]
        cache = root / "lavapipe-debs"
        cache.mkdir()
        expected = []
        for index, (package, version, digest, url) in enumerate(rows):
            deb = cache / url.rsplit("/", 1)[1]
            if warm:
                deb.write_text("damaged" if bad_hash and index == 0 else url)
            if not loader_matches or package != "libvulkan1":
                expected.append(str(deb))
        for name in ("lvp_icd.json", "VkLayer_khronos_validation.json"):
            (root / name).touch()
        (root / "packages.json").write_text(json.dumps(rows))
        stub = """
import json
import os
from pathlib import Path
import subprocess
import sys

root = Path(os.environ["RUNNER_TEMP"])
tool = Path(sys.argv[0]).name
args = sys.argv[1:]
rows = json.loads((root / "packages.json").read_text())
by_url = {row[3]: row[2] for row in rows}
if tool == "sudo":
    sys.exit(subprocess.call(args))
if tool == "curl":
    url = args[-1]
    assert url in by_url and "--retry-all-errors" in args
    Path(args[args.index("--output") + 1]).write_text(url)
    with (root / "downloads").open("a") as log:
        print(url, file=log)
elif tool == "sha256sum":
    url = Path(args[0]).read_text()
    digest = "0" * 64 if os.environ["BAD_HASH"] == "1" else by_url.get(url, "0" * 64)
    print(digest + "  " + args[0])
elif tool == "dpkg-query":
    if os.environ["LOADER_MATCHES"] != "1":
        sys.exit(1)
    version = next(row[1] for row in rows if row[0] == "libvulkan1")
    print("installed " + version, end="")
elif tool == "apt-get":
    (root / "apt-invoked").touch()
    assert "-S" not in args and not any(arg.startswith(("--snapshot", "APT::Snapshot", "Dir::Etc::")) for arg in args)
    if "install" in args:
        local = [arg for arg in args[args.index("install") + 1:] if not arg.startswith("-")]
        assert all(Path(deb).is_file() for deb in local)
        (root / "install.json").write_text(json.dumps(local))
elif tool == "dpkg":
    print(root / ("lvp_icd.json" if args[-1] == "mesa-vulkan-drivers" else "VkLayer_khronos_validation.json"))
"""
        for name in ("curl", "sha256sum", "sudo", "dpkg-query", "apt-get", "dpkg"):
            path = root / name
            path.write_text(f"#!{sys.executable}\n" + stub)
            path.chmod(0o700)
        environment = {**os.environ, "PATH": f"{root}{os.pathsep}{os.environ['PATH']}", "RUNNER_TEMP": str(root),
                       "GITHUB_ENV": str(root / "github-env"), "BAD_HASH": str(int(bad_hash and not warm)),
                       "LOADER_MATCHES": str(int(loader_matches))}
        result = subprocess.run(["sh", str(SCRIPTS / "ci-install-lavapipe.sh")], env=environment,
                                text=True, capture_output=True)
        return result, expected

    @staticmethod
    def smoke(root, cache):
        dotnet = root / "dotnet"
        dotnet.write_text(f"#!{sys.executable}\n" + """
import json
import os
from pathlib import Path
import sys
args = sys.argv[1:]
root = Path(os.environ["FIXTURE_ROOT"])
stage = "publish" if args[0] == "publish" else "launch"
overrides = {key: os.environ[key] for key in ("LD_LIBRARY_PATH", "LD_PRELOAD", "DYLD_LIBRARY_PATH",
             "DYLD_FALLBACK_LIBRARY_PATH", "DYLD_INSERT_LIBRARIES") if key in os.environ}
(root / (stage + ".json")).write_text(json.dumps({"args": args, "overrides": overrides}))
if stage == "launch":
    print("PASS " + " ".join(args[1:]))
""")
        dotnet.chmod(0o700)
        environment = {**os.environ, "PATH": f"{root}{os.pathsep}{os.environ['PATH']}", "FIXTURE_ROOT": str(root),
                       "KHAOZ_NATIVE_FEED": str(root / "feed"), "KHAOZ_NATIVE_VERSION": "1.2.3",
                       "NUGET_PACKAGES": str(cache)}
        environment.update({key: "" for key in ("LD_LIBRARY_PATH", "LD_PRELOAD", "DYLD_LIBRARY_PATH",
                            "DYLD_FALLBACK_LIBRARY_PATH", "DYLD_INSERT_LIBRARIES")})
        out = root / "out"
        out.mkdir()
        return subprocess.run(["sh", str(SCRIPTS.parent / "smoke/run.sh"), "osx-arm64", "jit", str(out)],
                              env=environment, text=True, capture_output=True)


if __name__ == "__main__":
    unittest.main()
