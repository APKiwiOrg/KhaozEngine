"""Exercise the desktop feed command against immutable Product CI archive fixtures."""

from concurrent.futures import ThreadPoolExecutor
import copy
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from xml.etree import ElementTree as ET
from zipfile import ZIP_DEFLATED, ZIP_STORED, ZipFile

ROOT = Path(__file__).resolve().parents[2]
NATIVE_SCRIPTS = ROOT / "native/scripts"
sys.path.insert(0, str(NATIVE_SCRIPTS))
from native_stage import LIBRARIES, read_inventory, sha256, write_inventory
from native_source import source_identity

STAGE_FIXTURE = runpy.run_path(str(Path(__file__).with_name("pack-stage-fixture.py")))
RUN = 9017
ATTEMPT = 2
BRANCH = "qualification-fixture"
VERSION = "25.0.0"
REPOSITORY = "APKiwiOrg/KhaozEngine"
NATIVE = "KhaozEngine.Native"
ADAPTERS = ("KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan")
PHYSICS = ("KhaozEngine.Physics", "KhaozEngine.Physics.Jolt")
DESKTOP_DEPENDENCIES = {
    NATIVE: (),
    PHYSICS[0]: (),
    PHYSICS[1]: (PHYSICS[0], NATIVE),
    "KhaozEngine.Collision": (),
    "KhaozEngine.Diagnostics": (),
    "KhaozEngine.Gpu": ("KhaozEngine.Diagnostics", "KhaozEngine.Primitives"),
    **{adapter: ("KhaozEngine.Diagnostics", "KhaozEngine.Gpu", NATIVE) for adapter in ADAPTERS},
    "KhaozEngine.Imaging": ("KhaozEngine.Primitives",),
    "KhaozEngine.Platform": (),
    "KhaozEngine.Primitives": (),
    "KhaozEngine.Render2D": ("KhaozEngine.Gpu", "KhaozEngine.Imaging", NATIVE,
                             "KhaozEngine.Primitives", "KhaozEngine.Windowing"),
    "KhaozEngine.Render3D": ("KhaozEngine.Collision", "KhaozEngine.Diagnostics", "KhaozEngine.Gpu", NATIVE,
                             PHYSICS[0], "KhaozEngine.Primitives", "KhaozEngine.Render2D", "KhaozEngine.Windowing"),
    "KhaozEngine.Windowing": ("KhaozEngine.Gpu", *ADAPTERS, NATIVE,
                              "KhaozEngine.Platform", "KhaozEngine.Primitives"),
}
PACKAGE_JOB = "Package: native"
PACKAGE_ARTIFACT = "khaoz-native-package"
PARTS = {f"Build: native-{rid}": f"khaoz-native-stage-{rid}" for rid in LIBRARIES}
PRODUCT_PLANNER = runpy.run_path(str(ROOT / "scripts/ci-product-build.py"))
PRODUCT_TEST_PARTS = PRODUCT_PLANNER["full_test_parts"]()
WINDOWS_TEST_PARTS = PRODUCT_PLANNER["full_windows_test_parts"]()
TEST_JOBS = ("Scope", "Linux x64 product", "Test: tooling", "Linux x64 water", "macOS ARM64 water",
             "Test: native-lint", "Test: native-sanitized-linux-x64", "Build: GPU test output",
             "Build: product test output", *(f"Test: product ({part})" for part in PRODUCT_TEST_PARTS),
             "Build: Windows product test output", *(f"Test: product Windows ({part})" for part in WINDOWS_TEST_PARTS),
             *(f"Test: native-tidy ({part})" for part in (1, 2, 3)),
             "Test: native-gpu-linux-x64", "Test: native-gpu-sanitized-linux-x64", "Test: native-gpu-osx-arm64",
             *(f"Test: native-gpu-faults-linux-x64 ({part})" for part in (1, 2, 3)),
             "Test: native-smoke-unsupported", "CI passed",
             *(f"Test: native-managed-{rid}" for rid in LIBRARIES),
             "Test: native-worlddata-linux-x64", "Test: native-worlddata-linux-arm64", "Test: native-worlddata-win-x64",
             *(f"Test: native-smoke-{rid}" for rid in LIBRARIES))
TARGET_RID = "linux-arm64"
TARGET_PART = f"khaoz-native-stage-{TARGET_RID}"


def git(repo, *args):
    return subprocess.check_output(["git", "-C", str(repo), "-c", "user.name=Fixture",
                                    "-c", "user.email=fixture@example.test", "-c", "core.hooksPath=/dev/null",
                                    "-c", "commit.gpgSign=false", *args], text=True).strip()


def write_archive(path, files, *, compression=ZIP_STORED):
    with ZipFile(path, "w", compression=compression) as archive:
        for name, data in files.items():
            archive.writestr(name, data)


def directory_archive(directory, path):
    files = {file.relative_to(directory).as_posix(): file.read_bytes()
             for file in sorted(directory.rglob("*")) if file.is_file()}
    write_archive(path, files)


def filename(package):
    return f"{package}.{VERSION}.nupkg"


def managed_asset(package):
    return f"lib/net10.0/{package}.dll"


def package_files(package, source, stage, dependencies):
    metadata = ET.Element("metadata")
    for name, text in (("id", package), ("version", VERSION), ("authors", "Fixture"),
                       ("description", "Qualification fixture"), ("readme", "README.md")):
        ET.SubElement(metadata, name).text = text
    ET.SubElement(metadata, "repository", type="git", url=f"https://github.com/{REPOSITORY}",
                  commit=source["commit"])
    group = ET.SubElement(ET.SubElement(metadata, "dependencies"), "group", targetFramework="net10.0")
    for dependency in dependencies:
        ET.SubElement(group, "dependency", id=dependency, version=f"[{VERSION}]")
    nuspec = ET.Element("package")
    nuspec.append(metadata)
    files = {f"{package}.nuspec": ET.tostring(nuspec), "README.md": b"Qualification fixture",
             managed_asset(package): b"fixture assembly"}
    if package == NATIVE:
        files.update({"lib/net10.0/KhaozEngine.Native.xml": b"<doc/>",
                      "_rels/.rels": b"<Relationships/>", "[Content_Types].xml": b"<Types/>",
                      "package/services/metadata/core-properties/nuget.psmdcp":
                          b"<coreProperties><lastModifiedBy>NuGet.Packaging, Version=7.9.1.0</lastModifiedBy></coreProperties>",
                      "LICENSE": b"Fixture license",
                      "THIRD-PARTY-NOTICES.txt": (stage / "THIRD-PARTY-NOTICES.txt").read_bytes(),
                      "buildTransitive/KhaozEngine.Native.targets": b"<Project/>"})
        for rid, library in LIBRARIES.items():
            files[f"runtimes/{rid}/native/{library}"] = (stage / f"lib/{rid}/{library}").read_bytes()
    return files


class ProductFixture:
    def __init__(self, root):
        self.root = root
        self.repo = root / "checkout"
        scripts = self.repo / "scripts"
        scripts.mkdir(parents=True)
        self.bin = root / "bin"
        self.bin.mkdir()
        for command in ("gh", "dotnet"):
            script = self.bin / command
            script.write_text(f"#!{sys.executable}\n"
                              f"import runpy\nfixture = runpy.run_path({str(Path(__file__).resolve())!r})\n"
                              f"fixture[{command!r}]()\n")
            script.chmod(0o755)
        STAGE_FIXTURE["copy_validation"](self.repo)
        shutil.copy2(NATIVE_SCRIPTS / "check-native-package.py", self.repo / "native/scripts")
        for script in ("qualify-desktop-feed.py", "qualification_product_run.py", "ci-product-build.py",
                       "pack-local-feed.sh", "pack-packages.sh", "pack-standard.sh", "tag-standard.sh",
                       "check-shader-package-graph.py", "check-doc-versions.sh"):
            path = ROOT / "scripts" / script
            if path.exists():
                shutil.copy2(path, scripts)
        (self.repo / ".github").mkdir(exist_ok=True)
        shutil.copy2(ROOT / ".github/ci-projects.json", self.repo / ".github")
        self.artifacts = root / "artifacts"
        self.artifacts.mkdir()
        self.repack = root / "repack"
        self.repack.mkdir()

    def commit(self):
        git(self.repo, "init", "-q", "-b", BRANCH)
        git(self.repo, "add", ".")
        git(self.repo, "commit", "-qm", "Qualification fixture")
        self.source = source_identity(self.repo / "native")
        self.stage = self.root / "stage"
        STAGE_FIXTURE["write_stage"](self.repo, self.stage)

    def scaffold_fake_pack(self):
        (self.repo / "Directory.Build.props").write_text(
            f"<Project>\n<PropertyGroup>\n<KhaozEngineVersion>{VERSION}</KhaozEngineVersion>\n"
            "</PropertyGroup>\n</Project>\n")
        (self.repo / ".gitignore").write_text("local-feed/\nignored-output/\n")
        self.commit()
        self.hosted_receipt({
            name: package_files(name, self.source, self.stage, dependencies)
            for name, dependencies in DESKTOP_DEPENDENCIES.items()
        })

    def hosted_receipt(self, packages):
        self.package = self.root / "official"
        feed = self.package / "feed"
        feed.mkdir(parents=True)
        for name, files in packages.items():
            write_archive(self.repack / filename(name), files, compression=ZIP_DEFLATED)
            if name in (NATIVE, *PHYSICS):
                write_archive(feed / filename(name), files)
        self.write_receipt()

    def write_receipt(self):
        native = self.package / "feed" / filename(NATIVE)
        shutil.copy2(self.stage / "inventory.json", self.package)
        (self.package / "receipt.json").write_text(json.dumps(
            {"archive": native.name, "sha256": sha256(native), "source": self.source}))

    def change_repack(self, package, *, assembly=None):
        path = self.repack / filename(package)
        with ZipFile(path) as archive:
            files = {name: archive.read(name) for name in archive.namelist()}
        asset = managed_asset(package)
        if assembly is None:
            del files[asset]
        else:
            files[asset] = assembly
        write_archive(path, files)

    def serve(self, fault):
        jobs, responses = [], {}
        self.uploads = {}
        commit = self.source["commit"]
        expected = {"id": RUN, "head_sha": commit, "head_branch": BRANCH, "event": "workflow_dispatch",
                    "path": ".github/workflows/product-ci.yml", "status": "completed", "conclusion": "success"}
        repo = {"id": 110, "full_name": REPOSITORY}
        run = dict(expected, repository=repo, head_repository=repo, run_attempt=ATTEMPT)
        responses[f"actions/runs/{RUN}"] = run
        responses[f"actions/runs/{RUN}/attempts/{ATTEMPT}"] = dict(
            run, run_attempt=1 if fault == "wrong-attempt" else ATTEMPT)
        files = read_inventory(self.stage)
        for job_id, name in enumerate((*PARTS, PACKAGE_JOB, *TEST_JOBS), start=10):
            if fault == "partial-stage" and PARTS.get(name) == TARGET_PART:
                continue
            if fault == "missing-test-job" and name == f"Test: native-managed-{TARGET_RID}":
                continue
            if fault == "missing-world-data-job" and name == f"Test: native-worlddata-{TARGET_RID}":
                continue
            if fault == "missing-sanitizer-job" and name == "Test: native-gpu-sanitized-linux-x64":
                continue
            conclusion = "cancelled" if fault == "cancelled-fault-part" and name == "Test: native-gpu-faults-linux-x64 (2)" else "success"
            job = {"name": name, "id": job_id, "run_id": RUN, "run_attempt": ATTEMPT,
                   "head_sha": commit, "status": "completed", "conclusion": conclusion, "steps": []}
            jobs.append(job)
            artifact = PARTS.get(name, PACKAGE_ARTIFACT if name == PACKAGE_JOB else None)
            if artifact is None:
                continue
            artifact_id = job_id + 100
            if name == PACKAGE_JOB:
                directory = self.package
                if fault == "extra-assets":
                    path = directory / "feed" / filename(NATIVE)
                    with ZipFile(path, "a") as package:
                        package.writestr("tools/extra.dll", b"extra asset")
                    self.write_receipt()
            else:
                rid = artifact.removeprefix("khaoz-native-stage-")
                part = self.root / artifact
                part.mkdir()
                supplied = "linux-x64" if fault == "wrong-rid" and artifact == TARGET_PART else rid
                entry = copy.deepcopy(files[supplied])
                if fault == "stale-tree" and artifact == TARGET_PART:
                    entry["source"]["tree"] = "d" * 40
                for section in ("lib", "symbols"):
                    shutil.copytree(self.stage / section / supplied, part / section / supplied)
                write_inventory(part, {supplied: entry})
                directory = part
            transport = self.artifacts / f"{artifact_id}.zip"
            directory_archive(directory, transport)
            digest = sha256(transport)
            self.uploads[artifact] = {"job": job_id, "id": artifact_id, "sha256": digest}
            branch = "other-branch" if fault == "wrong-branch" and artifact == TARGET_PART else BRANCH
            responses[f"actions/artifacts/{artifact_id}"] = {
                "id": artifact_id, "name": artifact, "expired": False, "digest": f"sha256:{digest}",
                "workflow_run": {"id": RUN + (fault == "mixed-run" and artifact == TARGET_PART),
                                 "repository_id": 110, "head_repository_id": 110,
                                 "head_sha": commit, "head_branch": branch}}
            log = self.artifacts / f"{job_id}.log"
            checkout = f"Run actions/checkout@{'a' * 40}"
            setup = f"Run actions/setup-dotnet@{'b' * 40}"
            upload = f"Run actions/upload-artifact@{'c' * 40}"
            job["steps"] = [dict(number=number, name=title, status="completed", conclusion="success")
                            for number, title in ((2, checkout), (3, setup), (4, upload))]
            rows = (f"##[group]{checkout}", f"Syncing repository: {REPOSITORY}",
                    "[command]/usr/bin/git log -1 --format=%H", commit, f"##[group]{setup}",
                    *(("KHAOZ_NATIVE_PACK_SDK=10.0.405",) if name == PACKAGE_JOB else ()),
                    f"##[group]{upload}", f"  name: {artifact}", "##[endgroup]",
                    f"SHA256 digest of uploaded artifact is {digest}",
                    f"Artifact {artifact} has been successfully uploaded! Final size is "
                    f"{transport.stat().st_size} bytes. Artifact ID is {artifact_id}")
            log.write_text("".join(f"2026-01-01T01:02:03Z {row}\n" for row in rows))
            responses[f"actions/jobs/{job_id}/logs"] = {"fixture_file": log.name}
            responses[f"actions/artifacts/{artifact_id}/zip"] = {"fixture_file": transport.name}
        responses[f"actions/runs/{RUN}/attempts/{ATTEMPT}/jobs?per_page=100"] = {
            "total_count": len(jobs), "jobs": jobs}
        (self.artifacts / "responses.json").write_text(json.dumps(responses))
        if fault in {"same-version-substitution", "managed-substitution"}:
            package = NATIVE if fault == "same-version-substitution" else PHYSICS[1]
            self.change_repack(package, assembly=b"another managed assembly with the same identity")
        if fault == "missing-adapter-dll":
            self.change_repack(ADAPTERS[0])
        if fault == "missing-consumer-root":
            (self.repack / filename("KhaozEngine.Render3D")).unlink()

    def qualify(self, *, real_dotnet=False, attempt=ATTEMPT, output=None):
        if real_dotnet:
            (self.bin / "dotnet").unlink()
        env = {**os.environ, "PATH": str(self.bin) + os.pathsep + os.environ["PATH"],
               "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": os.devnull,
               "KE_FEED_FIXTURE": str(self.root)}
        return subprocess.run([sys.executable, "-B", "scripts/qualify-desktop-feed.py",
                               "--run", str(RUN), "--attempt", str(attempt), "--branch", BRANCH,
                               "--output", str(output if output is not None else self.root / "output")],
                              cwd=self.repo, env=env, text=True, capture_output=True)


def gh():
    root = Path(os.environ["KE_FEED_FIXTURE"]) / "artifacts"
    endpoint = sys.argv[-1].removeprefix(f"repos/{REPOSITORY}/")
    responses = json.loads((root / "responses.json").read_text())
    if endpoint not in responses:
        sys.stdout.buffer.write(b"HTTP/2 404 Not Found\r\n\r\n")
        sys.stderr.write("HTTP 404\n")
        sys.exit(1)
    response = responses[endpoint]
    content = (root / response["fixture_file"]).read_bytes() if "fixture_file" in response else json.dumps(response).encode()
    sys.stdout.buffer.write(b"HTTP/2 200 OK\r\n\r\n" + content)


def dotnet():
    command, target, *args = sys.argv[1:]
    if command != "pack":
        sys.exit(2)
    output = Path(args[args.index("-o") + 1])
    packages = Path(os.environ["KE_FEED_FIXTURE"]) / "repack"
    for package in packages.glob("*.nupkg"):
        is_native = package.name == filename(NATIVE)
        if (target.endswith(".slnx") and not is_native) or (target.endswith(f"{NATIVE}.csproj") and is_native):
            shutil.copyfile(package, output / package.name)


def qualify_case(root, fault):
    root.mkdir()
    fixture = ProductFixture(root)
    fixture.scaffold_fake_pack()
    fixture.serve(fault)
    output = fixture.repo / "ignored-output" if fault == "checkout-output" else root / "output"
    result = fixture.qualify(attempt=ATTEMPT + (fault == "nonexistent-attempt"), output=output)
    return root, fixture, output, result


class DesktopFeedTests(unittest.TestCase):
    def test_run_pinned_feed_accepts_one_control_and_refuses_each_mismatch(self):
        cases = {
            "control": (None, {}),
            "wrong-attempt": ("WRONG_ATTEMPT", {"run": RUN, "expected_attempt": ATTEMPT, "actual_attempt": 1}),
            "nonexistent-attempt": ("WRONG_ATTEMPT", {
                "run": RUN, "expected_attempt": ATTEMPT + 1, "actual_attempt": ATTEMPT}),
            "mixed-run": ("MIXED_RUN", {"artifact": 110, "expected_run": RUN, "actual_run": RUN + 1}),
            "wrong-branch": ("WRONG_BRANCH", {"artifact": 110, "expected_branch": BRANCH, "actual_branch": "other-branch"}),
            "partial-stage": ("PARTIAL_STAGE", {"missing": ["Build: native-linux-arm64"]}),
            "missing-test-job": ("PRODUCT_RUN", {"missing": [f"Test: native-managed-{TARGET_RID}"]}),
            "missing-world-data-job": ("PRODUCT_RUN", {"missing": [f"Test: native-worlddata-{TARGET_RID}"]}),
            "missing-sanitizer-job": ("PRODUCT_RUN", {"missing": ["Test: native-gpu-sanitized-linux-x64"]}),
            "cancelled-fault-part": ("PRODUCT_RUN", {"missing": ["Test: native-gpu-faults-linux-x64 (2)"]}),
            "wrong-rid": ("WRONG_RID", {"expected": [TARGET_RID], "actual": ["linux-x64"]}),
            "stale-tree": ("STALE_TREE", {"rid": TARGET_RID, "actual": {"tree": "d" * 40}}),
            "extra-assets": ("EXTRA_ASSETS", {"extra": ["tools/extra.dll"]}),
            "same-version-substitution": ("SAME_VERSION_SUBSTITUTION", {
                "id": NATIVE, "version": VERSION, "changed": [managed_asset(NATIVE)]}),
            "managed-substitution": ("SAME_VERSION_SUBSTITUTION", {
                "id": PHYSICS[1], "version": VERSION, "changed": [managed_asset(PHYSICS[1])]}),
            "missing-adapter-dll": ("MISSING_ASSETS", {
                "id": ADAPTERS[0], "missing": [managed_asset(ADAPTERS[0])]}),
            "missing-consumer-root": ("MISSING_ASSETS", {"missing": ["KhaozEngine.Render3D"]}),
            "checkout-output": ("PRIVATE_FEED", {}),
        }
        with tempfile.TemporaryDirectory() as temp, ThreadPoolExecutor(max_workers=4) as pool:
            runs = {fault: pool.submit(qualify_case, Path(temp) / fault, fault) for fault in cases}
            self.check_cases(cases, runs)

    def check_cases(self, cases, runs):
        for fault, (reason, fields) in cases.items():
            with self.subTest(fault=fault):
                root, fixture, output, result = runs[fault].result()
                if reason:
                    self.assertEqual(result.returncode, 21, result.stderr)
                    problem = json.loads(result.stderr.splitlines()[-1])
                    self.assertEqual(problem["reason"], f"KHAOZ_FEED_{reason}")
                    for name, value in fields.items():
                        actual = problem["identifiers"][name]
                        if isinstance(value, dict):
                            actual = {key: actual[key] for key in value}
                        self.assertEqual(actual, value)
                    identifiers = problem["identifiers"]
                    if fault in {"mixed-run", "wrong-branch"}:
                        self.assertEqual(identifiers["job"], fixture.uploads[TARGET_PART]["job"])
                    if fault in {"same-version-substitution", "managed-substitution"}:
                        archive = filename(fields["id"])
                        self.assertEqual(identifiers["product_ci_sha256"], sha256(fixture.package / "feed" / archive))
                        self.assertEqual(identifiers["repack_sha256"], sha256(fixture.repack / archive))
                    if fault == "checkout-output":
                        self.assertEqual(identifiers["output"], str(output.resolve()))
                    self.assertFalse(output.exists())
                    continue
                self.assertEqual(result.returncode, 0, result.stderr)
                manifest = json.loads((output / "manifest.json").read_text())
                self.assertEqual(manifest["schema"], 2)
                self.assertEqual(manifest["source"], fixture.source)
                self.assertEqual(manifest["producer"]["run"], RUN)
                self.assertEqual(manifest["producer"]["attempt"], ATTEMPT)
                self.assertEqual(manifest["producer"]["pack_sdk"], "10.0.405")
                self.assertEqual(set(manifest["producer"]["rid_artifacts"]), set(LIBRARIES))
                self.assertEqual(manifest["inventory_sha256"], sha256(output / "inventory.json"))
                self.assertEqual(read_inventory(output), read_inventory(fixture.stage))
                self.assertEqual({entry["id"] for entry in manifest["packages"]}, set(DESKTOP_DEPENDENCIES))
                self.assertEqual({item.name for item in output.iterdir()},
                                 {"manifest.json", "inventory.json", *(filename(id) for id in DESKTOP_DEPENDENCIES)})
                for entry in manifest["packages"]:
                    self.assertEqual(entry["version"], VERSION)
                    self.assertEqual(entry["sha256"], sha256(output / entry["archive"]))
                    hosted = entry["id"] == NATIVE
                    self.assertEqual(entry["origin"], "product-ci" if hosted else "cumulative-pack")
                    directory = fixture.package / "feed" if hosted else fixture.repack
                    self.assertEqual(entry["sha256"], sha256(directory / entry["archive"]))
                comparisons = manifest["package_comparisons"]
                self.assertEqual(set(comparisons), {NATIVE, *PHYSICS})
                for id in (NATIVE, *PHYSICS):
                    archive = filename(id)
                    self.assertEqual(comparisons[id], {
                        "comparison": "identical-content",
                        "product_ci_sha256": sha256(fixture.package / "feed" / archive),
                        "repack_sha256": sha256(fixture.repack / archive),
                    })
                again = fixture.qualify()
                self.assertEqual(again.returncode, 21, again.stderr)
                self.assertEqual(json.loads(again.stderr.splitlines()[-1])["reason"], "KHAOZ_FEED_OUTPUT_EXISTS")
                native = output / filename(NATIVE)
                self.assertEqual(sha256(native), sha256(fixture.package / "feed" / native.name))


if __name__ == "__main__":
    unittest.main()
