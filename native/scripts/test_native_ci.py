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
SANITIZER_IMAGE = SCRIPTS.parent / "ci/sanitizer.Dockerfile"
CHECK_RESULTS = runpy.run_path(str(SCRIPTS / "check-required-tests.py"))["check_results"]
LOADER_NAMES = [
    "KhaozEngine.Tests.Native.NativeLoaderTests." + name for name in (
        "LoaderRefusesUninstalledLibrary", "LoaderRefusesWhenHostResolutionFails", "LoaderRefusesStaleAbi",
        "LoaderRefusesMissingDiagnosticExport", "LastErrorIsThreadLocal", "LastErrorIsValidUtf8",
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
    def test_headless_linux_refuses_each_optional_library_family(self):
        check = ["sh", str(SCRIPTS.parent / "smoke/check-headless-linux.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            libraries = root / "system libraries"
            libraries.mkdir()
            self.assertEqual(subprocess.run([*check, str(libraries)]).returncode, 0)
            for name in ("libX11.so.6", "libXext.so.6", "libXfixes.so.3", "libXi.so.6", "libXrandr.so.2",
                         "libxcb.so.1", "libwayland-client.so.0", "libxkbcommon.so.0",
                         "libasound.so.2", "libpulse.so.0", "libpipewire-0.3.so.0", "libvulkan.so.1"):
                with self.subTest(name=name):
                    library = libraries / name
                    library.touch()
                    result = subprocess.run([*check, str(libraries)], capture_output=True)
                    self.assertEqual(result.returncode, 1)
                    library.unlink()

    def test_headless_linux_checks_alternate_loader_paths(self):
        check = ["sh", str(SCRIPTS.parent / "smoke/check-headless-linux.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            libraries = root / "system libraries"
            alternate = root / "alternate libraries"
            libraries.mkdir()
            alternate.mkdir()
            cache_tool = root / "ldconfig"
            cache_tool.write_text('#!/bin/sh\ncat "$HEADLESS_FIXTURE_CACHE"\n')
            cache_tool.chmod(0o700)
            cache = root / "cache.txt"
            for location in ("LD_LIBRARY_PATH", "symlink", "cache"):
                with self.subTest(location=location):
                    environment = os.environ.copy()
                    environment.pop("LD_LIBRARY_PATH", None)
                    link = libraries / "nested"
                    if location == "symlink":
                        link.symlink_to(alternate, target_is_directory=True)
                    elif location == "LD_LIBRARY_PATH":
                        environment[location] = str(alternate)
                    args = [*check, str(libraries)]
                    library = alternate / "libvulkan.so.1"
                    if location == "cache":
                        environment["PATH"] = f"{root}{os.pathsep}{environment['PATH']}"
                        environment["HEADLESS_FIXTURE_CACHE"] = str(cache)
                        args.insert(-1, "--loader-cache")
                        cache.write_text("")
                    self.assertEqual(subprocess.run(args, env=environment).returncode, 0)
                    library.touch()
                    if location == "cache":
                        cache.write_text(f"libvulkan.so.1 (libc6) => {alternate}/renamed.so\n")
                    self.assertEqual(subprocess.run(args, env=environment, capture_output=True).returncode, 1)
                    library.unlink()
                    if location == "symlink":
                        link.unlink()

    def test_headless_linux_prunes_only_unsearchable_directories(self):
        check = ["sh", str(SCRIPTS.parent / "smoke/check-headless-linux.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            libraries = root / "system libraries"
            private = root / "private"
            libraries.mkdir()
            private.mkdir()
            (libraries / "linked private").symlink_to(private, target_is_directory=True)
            (private / "libvulkan.so.1").touch()
            credentials = {}
            if os.geteuid() == 0:
                root.chmod(0o755)
                credentials = {"user": 65534, "group": 65534, "extra_groups": []}
            try:
                for mode, expected in ((0o000, 0), (0o111, 1)):
                    with self.subTest(mode=oct(mode)):
                        private.chmod(mode)
                        result = subprocess.run([*check, str(libraries)], capture_output=True, text=True,
                                                **credentials)
                        self.assertEqual(result.returncode, expected, result.stderr)
            finally:
                private.chmod(0o700)

    def test_headless_smoke_resolves_loader_paths_from_probe_directory(self):
        step = WORKFLOW.read_text(encoding="utf-8").split(
            "- name: 'Test: native package JIT on headless Linux SDK'\n", 1)[1].split("\n      - name: ", 1)[0]
        self.assertRegex(step, r'native/smoke/run\.sh "\$RID" jit /out --headless-linux /\S')
        run = ["sh", str(SCRIPTS.parent / "smoke/run.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            source = root / "source"
            libraries = root / "system libraries"
            bin_dir = root / "bin"
            for directory in (source, libraries, bin_dir):
                directory.mkdir()
            for name, script in {
                "dotnet": (
                    '[ "$1" != publish ] || exit 0\n'
                    'pwd > "$HEADLESS_PROBE_CWD"\n'
                    'printf "PASS %s %s\\n" "$2" "$3"\n'
                ),
                "ldconfig": "exit 0\n",
                "mkdir": (
                    '"$HEADLESS_REAL_MKDIR" "$@" || exit\n'
                    'if [ "${HEADLESS_POISON_CWD:-}" = 1 ]; then touch "$1/libvulkan.so.1"; fi\n'
                ),
            }.items():
                tool = bin_dir / name
                tool.write_text("#!/bin/sh\n" + script)
                tool.chmod(0o700)
            for loader_path in ("../runtime", ":"):
                for forbidden in (False, True):
                    with self.subTest(loader_path=loader_path, forbidden=forbidden):
                        out = Path(tempfile.mkdtemp(dir=root))
                        runtime = out / "runtime"
                        runtime.mkdir()
                        marker = out / "probe-cwd"
                        environment = {
                            **os.environ, "PATH": f"{bin_dir}{os.pathsep}{os.environ['PATH']}",
                            "LD_LIBRARY_PATH": loader_path, "KHAOZ_NATIVE_FEED": str(root),
                            "KHAOZ_NATIVE_VERSION": "1.0.0", "NUGET_PACKAGES": str(out / "cache"),
                            "HEADLESS_PROBE_CWD": str(marker), "HEADLESS_REAL_MKDIR": shutil.which("mkdir"),
                            "HEADLESS_POISON_CWD": str(int(forbidden and loader_path == ":")),
                        }
                        if forbidden and loader_path == "../runtime":
                            (runtime / "libvulkan.so.1").touch()
                        result = subprocess.run([*run, "linux-x64", "jit", str(out), "--headless-linux", str(libraries)],
                                                cwd=source, env=environment, capture_output=True, text=True)
                        self.assertEqual(result.returncode, int(forbidden), result.stderr or result.stdout)
                        if forbidden:
                            self.assertFalse(marker.exists())
                        else:
                            self.assertEqual(Path(marker.read_text().strip()), out / "working")

    def test_same_count_cannot_replace_a_required_case(self):
        for suite, names in (("loader", LOADER_NAMES), ("ctest", CTEST_NAMES)):
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite), len(names))
            for name in names:
                with self.subTest(suite=suite, name=name), self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, ["unrelated" if item == name else item for item in names]), suite)

    def test_selected_ctest_domain_requires_each_declared_case(self):
        suite = "ctest"
        domain_cases = ["gpu.RequiredFirst", "gpu.RequiredSecond"]
        names = CTEST_NAMES + domain_cases
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "gpu.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text("\n".join(domain_cases) + "\n", encoding="utf-8")
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite, "gpu", native), len(names))
            for name in domain_cases:
                with self.subTest(name=name), self.assertRaises(ValueError):
                    incomplete = results(suite, ["unrelated" if item == name else item for item in names])
                    CHECK_RESULTS(incomplete, suite, "gpu", native)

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
        build = next((step for step in lint.split("\n      - ") if "uses: docker/build-push-action@" in step), "")
        self.assertIn("build-args: DOMAINS=${{ env.DOMAINS }}", build)
        image = SANITIZER_IMAGE.read_text(encoding="utf-8")
        self.assertIn("ARG DOMAINS", image.splitlines())
        install = next(line.strip().removeprefix("&& ").removesuffix("\\").strip()
                       for line in image.splitlines() if 'install-linux-build-packages.sh "$DOMAINS" ubuntu' in line)
        install = install.replace("/tmp/khaoz-native/scripts/", "native/scripts/", 1)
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
