"""Check required native results and the selected domain through the lint wiring."""

import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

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


if __name__ == "__main__":
    unittest.main()
