"""Check required native results and the selected domain through the lint wiring."""

import hashlib
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from zipfile import ZipFile

SCRIPTS = Path(__file__).resolve().parent
WORKFLOW = SCRIPTS.parents[1] / ".github/workflows/product-ci.yml"
CHECK_RESULTS = runpy.run_path(str(SCRIPTS / "check-required-tests.py"))["check_results"]
LOADER_NAMES = [
    "KhaozEngine.Tests.Native.NativeLoaderTests." + name for name in (
        "LoaderRefusesUninstalledLibrary", "LoaderRefusesWhenHostResolutionFails", "LoaderRefusesStaleAbi",
        "LoaderRefusesMissingDiagnosticExport", "LoaderRefusesMissingAbiExport", "LastErrorIsThreadLocal", "LastErrorIsValidUtf8",
        "GpuBindingsMatchNativeLayout",
        "ChildResolvesStagedLibraryFromTestOutput", "NativeGateHonorsOptIn(value: null)",
        'NativeGateHonorsOptIn(value: "0")', 'NativeGateHonorsOptIn(value: "1")',
        'DeferredNativeTheoryReportsFailure(source: "empty", installed: True)',
        'DeferredNativeTheoryReportsFailure(source: "empty", installed: False)',
        'DeferredNativeTheoryReportsFailure(source: "null", installed: True)',
        'DeferredNativeTheoryReportsFailure(source: "throw", installed: False)',
        "LoaderAcceptsCurrentAbi(flattened: False)", "LoaderAcceptsCurrentAbi(flattened: True)",
        "LayoutComparisonUsesNativeSizeAndOffsets(fixture: 0, matches: True)",
        "LayoutComparisonUsesNativeSizeAndOffsets(fixture: 1, matches: False)",
    )
]
CTEST_NAMES = ["abi.AbiHeaderIsC11", "khaoz_native_abi"]


def results(suite, names, skipped=None):
    root = ET.Element("testsuite" if suite == "ctest" else "TestRun")
    if suite != "ctest":
        ET.SubElement(root, "Counters", total=str(len(names)))
    for name in names:
        if suite != "ctest":
            ET.SubElement(root, "UnitTestResult", testName=name, outcome="NotExecuted" if name == skipped else "Passed")
        else:
            case = ET.SubElement(root, "testcase", name=name, status="notrun" if name == skipped else "run")
            if name == skipped:
                ET.SubElement(case, "skipped")
    return root


class NativeCiTests(unittest.TestCase):
    def test_same_count_cannot_replace_a_required_case(self):
        for suite, names in (("loader", LOADER_NAMES), ("ctest", CTEST_NAMES)):
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite), len(names))
            for name in names:
                with self.subTest(suite=suite, name=name), self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, ["unrelated" if item == name else item for item in names]), suite)

    def test_selected_ctest_domain_requires_each_declared_case(self):
        suite = "ctest"
        domain_cases = ["example.RequiredFirst", "example.RequiredSecond"]
        names = CTEST_NAMES + domain_cases
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "example.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text("\n".join(domain_cases) + "\n", encoding="utf-8")
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite, "example", native), len(names))
            for name in domain_cases:
                with self.subTest(name=name), self.assertRaises(ValueError):
                    incomplete = results(suite, ["unrelated" if item == name else item for item in names])
                    CHECK_RESULTS(incomplete, suite, "example", native)

    def test_gpu_manifest_requires_each_case_in_its_job(self):
        abi = "gpu.Abi.DescriptorSize"
        driver = "gpu.Device.BufferTransfer"
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "gpu.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text(f"{abi}\n{driver}\n", encoding="utf-8")
            for suite, names, required in (
                ("ctest", CTEST_NAMES + [abi], abi),
                ("ctest-gpu-abi", [abi], abi),
                ("ctest-gpu", [driver], driver),
            ):
                domains = "gpu" if suite == "ctest" else ""
                with self.subTest(suite=suite):
                    self.assertEqual(CHECK_RESULTS(results("ctest", names), suite, domains, native), len(names))
                    for invalid in (["unrelated" if name == required else name for name in names], names + [required]):
                        with self.assertRaises(ValueError):
                            CHECK_RESULTS(results("ctest", invalid), suite, domains, native)

    def test_gpu_manifest_rejects_an_empty_abi_or_driver_group(self):
        abi = "gpu.Abi.DescriptorSize"
        driver = "gpu.Device.BufferTransfer"
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "gpu.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text(f"{abi}\n{driver}\n", encoding="utf-8")
            self.assertEqual(CHECK_RESULTS(results("ctest", CTEST_NAMES + [abi]), "ctest", "gpu", native),
                             len(CTEST_NAMES) + 1)
            self.assertEqual(CHECK_RESULTS(results("ctest", [driver]), "ctest-gpu", native=native), 1)
            for manifest in (abi, driver):
                declaration.write_text(manifest + "\n", encoding="utf-8")
                for suite, names, domains in (
                    ("ctest", CTEST_NAMES + ([abi] if manifest == abi else []), "gpu"),
                    ("ctest-gpu-abi", CTEST_NAMES + ([abi] if manifest == abi else []), ""),
                    ("ctest-gpu", [driver if manifest == driver else "unrelated"], ""),
                ):
                    with self.subTest(manifest=manifest, suite=suite), self.assertRaises(ValueError):
                        CHECK_RESULTS(results("ctest", names), suite, domains, native)

    def test_required_cases_must_execute_and_pass(self):
        for suite, names in (("loader", LOADER_NAMES), ("ctest", CTEST_NAMES)):
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite), len(names))
            with self.subTest(suite=suite), self.assertRaises(ValueError):
                CHECK_RESULTS(results(suite, names, skipped=names[0]), suite)

    def test_registered_managed_project_must_execute_a_native_case(self):
        suite = "managed"
        self.assertEqual(CHECK_RESULTS(results(suite, ["native case"]), suite), 1)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, []), suite)

    def test_registered_managed_project_refuses_skipped_cases(self):
        suite = "managed"
        names = ["passing native case", "second native case"]
        self.assertEqual(CHECK_RESULTS(results(suite, names), suite), 2)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, names, skipped=names[1]), suite)

    def test_added_area_drives_lint_prerequisites_and_sanitizer_configuration(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        lint = workflow.split("\n  native-lint:\n", 1)[1].split("\n  ci-passed:\n", 1)[0]
        self.assertIn("DOMAINS: ${{ needs.scope.outputs.native-domains }}", lint)
        install = next(line.strip() for line in lint.splitlines() if "install-linux-build-packages.sh" in line)
        configure = next(line.strip() for line in lint.splitlines() if "cmake --preset linux-x64-asan" in line)

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            scripts = root / "native/scripts"
            packages = root / "native/ci/linux-lint-packages"
            scripts.mkdir(parents=True)
            packages.mkdir(parents=True)
            shutil.copy(SCRIPTS / "install-linux-build-packages.sh", scripts)
            (root / "native/areas.txt").write_text("core core\ndraw gpu\n", encoding="ascii")
            (packages / "gpu.txt").write_text("libgraphics-dev\n", encoding="ascii")
            domain = subprocess.check_output([sys.executable, "-B", str(SCRIPTS / "check-native-abi.py"),
                                              "--root", str(root), "--list-domains"], text=True).strip()
            tools = root / "bin"
            tools.mkdir()
            apt = tools / "apt-get"
            apt.write_text('#!/bin/sh\nprintf "%s\\n" "$@"\n')
            apt.chmod(0o700)
            environment = {**os.environ, "DOMAINS": domain, "PATH": f"{tools}{os.pathsep}{os.environ['PATH']}"}
            output = subprocess.check_output(
                ["bash", "-ec", 'sudo() { "$@"; }; cmake() { printf "%s\\n" "$@"; }; ' + install + "\n" + configure],
                cwd=root, env=environment, text=True)
            self.assertEqual(output.splitlines(),
                             ["install", "-y", "libgraphics-dev", "--preset", "linux-x64-asan",
                              "-DKHAOZ_NATIVE_DOMAINS=gpu"])


class NativeHandoffTests(unittest.TestCase):
    def test_package_rejects_an_extra_managed_payload(self):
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
                    for rid, library in libraries.items():
                        archive.writestr(f"runtimes/{rid}/native/{library}", b"runtime")
                    if extra:
                        archive.writestr(extra, b"extra")
            from native_stage import LIBRARIES as libraries
            entries = {rid: {"library": {"size": 7, "sha256": hashlib.sha256(b"runtime").hexdigest()}}
                       for rid in libraries}
            (root / "inventory.json").write_text(json.dumps(entries))
            write_package()
            check(package, root, "1.2.3")
            write_package("ref/net10.0/Unlisted.dll")
            with self.assertRaises(ValueError):
                check(package, root, "1.2.3")

    def test_synthetic_pr_merge_matches_the_run_and_canonical_merge_ref(self):
        resolver = runpy.run_path(str(SCRIPTS.parents[1] / "scripts/resolve-native-stage.py"))
        from unittest.mock import patch
        verified = resolver["verified_checkout"]
        head, base, merge, tree, native = (letter * 40 for letter in "abcde")
        source = {"commit": merge, "tree": tree, "native_inputs": native}
        run = {"event": "pull_request", "headSha": head, "databaseId": 12}
        details = {"event": "pull_request", "head_sha": head,
                   "pull_requests": [{"number": 8, "head": {"sha": head}, "base": {"sha": base}}]}
        evidence = {"actions/runs/12": details, "git/ref/pull/8/merge": {"object": {"type": "commit", "sha": merge}}}
        with patch.dict(verified.__globals__, {"checkout_identity": lambda _: (source, [base, head]),
                                               "github_object": evidence.__getitem__}):
            self.assertTrue(verified(run, source))
            self.assertFalse(verified({**run, "event": "push"}, source))
            self.assertFalse(verified(run, {**source, "tree": native}))
            self.assertFalse(verified(run, {**source, "native_inputs": tree}))
            evidence["git/ref/pull/8/merge"]["object"]["sha"] = base
            self.assertFalse(verified(run, source))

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
