"""Offline checks of the workflow lines that run the native renderer in CI."""

import functools
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "native/scripts"))
from test_native_ci import REQUIRED_TEST_GATE, results

WORKFLOW = (ROOT / ".github/workflows/cross-platform-gpu.yml").read_text(encoding="utf-8")
PLAN = runpy.run_path(str(ROOT / "scripts/gpu-test-shards.py"))
ROUTES = runpy.run_path(str(ROOT / "scripts/ci_product_pr_routes.py"))


@functools.cache
def planned(renderer="native", event="workflow_dispatch"):
    """The planner's outputs for one event over the workflow's own leg table."""
    table = WORKFLOW.split("          all='", 1)[1].split("'\n", 1)[0]
    env = dict(os.environ, EVENT=event, RENDERER=renderer, BAKE="false", RENDER_FILTER="",
               VULKAN_IMPLEMENTATION="stock", METAL_IMPLEMENTATION="stock")
    run = subprocess.run([sys.executable, "-B", str(ROOT / "scripts/gpu-test-shards.py"), "expand"], input=table,
                         env=env, capture_output=True, text=True, check=True)
    return {name: json.loads(value) if value[:1] in "[{" else value
            for name, value in (line.split("=", 1) for line in run.stdout.splitlines())}


def renderer_entries():
    return [entry for entry in planned()["matrix"]["include"] if entry.get("nativeRenderer")]


def evaluate(expression, context):
    """A GitHub expression made of names, literals, !, ==, !=, && and ||."""
    python = re.sub(r"\b(?:matrix|needs|env)(?:\.[\w-]+)+", lambda name: repr(context.get(name[0], "")), expression)
    python = python.replace("&&", " and ").replace("||", " or ").replace("always()", "True")
    python = re.sub(r"\bfalse\b", "False", re.sub(r"\btrue\b", "True", python))
    return eval(re.sub(r"!(?!=)", " not ", python).strip(), {"__builtins__": {}})


def matrix_context(entry):
    return {f"matrix.{name}": value for name, value in entry.items()}


def step(name):
    """One step of the workflow, from its name to the next step."""
    return WORKFLOW.split(f"      - name: {name}\n", 1)[1].split("\n      - ", 1)[0]


def block(text):
    return textwrap.dedent(text.split("        run: |\n", 1)[1])


def roster_asserts_an_armed_layer(suite):
    classes = {row.split("(", 1)[0].split(".")[-2] for row in REQUIRED_TEST_GATE["REQUIRED"][suite]}
    return any("ValidationState.Armed" in path.read_text(encoding="utf-8-sig")
               for name in sorted(classes)
               for path in (ROOT / "KhaozEngine.Render.Tests/Gpu").glob(f"{name}*.cs"))


class ValidationTierTests(unittest.TestCase):
    def test_every_vulkan_renderer_entry_takes_the_tier_its_roster_asserts(self):
        expression = re.search(r"VULKAN_VALIDATION_ARMED: \$\{\{ (.+?) \}\}", WORKFLOW)[1]
        self.assertIn("KE_VULKAN_VALIDATION: ${{ env.VULKAN_VALIDATION_ARMED }}", step("Run test suite"))
        entries = [entry for entry in renderer_entries() if entry["backend"] == "vulkan-native"]
        self.assertEqual({"vulkan-native", "windows-vulkan-native"}, {entry["leg"] for entry in entries})
        asserted = {entry["leg"]: roster_asserts_an_armed_layer(f"{entry['leg']}-renderer") for entry in entries}
        for entry in entries:
            with self.subTest(leg=entry["leg"], part=entry["shard"]):
                self.assertTrue(asserted[entry["leg"]])
                self.assertEqual("strict", evaluate(expression, matrix_context(entry)))


def provider_part(root, library="staged", device="llvmpipe (LLVM 1.2.3, 256 bits)"):
    """A Windows part's setup record, its test host library and the device line of its output."""
    host = root / "KhaozEngine.Render.Tests/bin/Release/net10.0/runtimes/win-x64/native"
    host.mkdir(parents=True)
    (host / "khaoz_native.dll").write_bytes(library.encode())
    results = root / "TestResults"
    results.mkdir(exist_ok=True)
    record = {"library": hashlib.sha256(b"staged").hexdigest(), "compiler": "LLVM 1.2.3"}
    (results / "windows-vulkan-provider.json").write_text(json.dumps(record), encoding="utf-8")
    return "" if device is None else f"  KE_NATIVE_RENDERER_DEVICE {device}\n"


class ProviderRecordTests(unittest.TestCase):
    def test_a_windows_part_refuses_another_library_or_driver_and_records_its_device(self):
        for label, part, status in (
            ("staged", {}, 0),
            ("another library", {"library": "rebuilt"}, 1),
            ("another driver", {"device": "llvmpipe (LLVM 9.9.9, 256 bits)"}, 1),
            ("no device", {"device": None}, 1),
        ):
            with self.subTest(label=label), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                (root / "TestResults").mkdir()
                (root / "TestResults/suite-output.log").write_text(provider_part(root, **part), encoding="utf-8")
                run = subprocess.run(
                    [sys.executable, "-B", str(ROOT / "scripts/native_renderer_provider.py"),
                     "TestResults/windows-vulkan-provider.json", "TestResults/suite-output.log",
                     "KhaozEngine.Render.Tests/bin/Release/net10.0"], cwd=root, capture_output=True, text=True)
                self.assertEqual(status, run.returncode, run.stderr)
                record = json.loads((root / "TestResults/windows-vulkan-provider.json").read_text(encoding="utf-8"))
                self.assertEqual(part.get("device", "llvmpipe (LLVM 1.2.3, 256 bits)"),
                                 record["devices"][0] if record["devices"] else None)


@unittest.skipUnless(shutil.which("pwsh"), "PowerShell is not installed")
class WindowsSetupTests(unittest.TestCase):
    def test_the_windows_step_installs_the_layer_for_native_renderer_parts_and_provider_contracts(self):
        prepare = step("Prepare the Windows Vulkan provider")
        setup_expression = re.search(r"^          VALIDATION: \$\{\{ (.+?) \}\}", prepare, re.M)[1]
        suite_expression = re.search(r"VULKAN_VALIDATION_ARMED: \$\{\{ (.+?) \}\}", WORKFLOW)[1]
        entries = [entry for event in ("workflow_dispatch", "pull_request")
                   for entry in planned("both", event)["matrix"]["include"] if entry["leg"] == "windows-vulkan-native"]
        self.assertTrue(entries)
        for entry in entries:
            with self.subTest(shard=entry["shard"], full=entry["full"], renderer=entry.get("nativeRenderer", False)):
                context = matrix_context(entry)
                armed = evaluate(suite_expression, context)
                required = bool(entry.get("nativeRenderer"))
                self.assertEqual(required, bool(armed))
                validation = evaluate(setup_expression, {**context, "env.VULKAN_VALIDATION_ARMED": armed})
                self.assertEqual(required or entry["shard"] == "rest", bool(validation))
        for tier, asked in (("strict", "True"), ("", "False")):
            with self.subTest(tier=tier), tempfile.TemporaryDirectory() as directory:
                tests = Path(directory) / "scripts/tests"
                tests.mkdir(parents=True)
                (tests / "windows-vulkan-drivers.test.ps1").write_text("", encoding="utf-8")
                (tests.parent / "setup-windows-vulkan-leg.ps1").write_text(
                    "param($Destination, [switch]$Evidence, [switch]$Validation)\n\"asked=$Validation\"\n",
                    encoding="utf-8")
                run = subprocess.run(["pwsh", "-NoProfile", "-Command", block(prepare)], cwd=directory,
                                     env=dict(os.environ, VALIDATION=tier, EVIDENCE="false", RUNNER_TEMP=directory),
                                     capture_output=True, text=True, check=True)
                self.assertIn(f"asked={asked}", run.stdout.splitlines())

    def test_the_windows_driver_leaves_out_avx512_in_every_later_step(self):
        calls = ("[Management.Automation.Language.Parser]::ParseFile("
                 "(Resolve-Path ./scripts/setup-windows-vulkan-leg.ps1).ProviderPath, [ref]$null, [ref]$null)"
                 ".EndBlock.Statements.Extent.Text")
        setup = subprocess.run(["pwsh", "-NoProfile", "-Command", calls], cwd=ROOT, capture_output=True, text=True,
                               check=True)
        statements = setup.stdout.splitlines()
        self.assertLess(statements.index("Disable-DriverAvx512"), statements.index("if (-not $Evidence) { return }"))
        for reported, status in (("0", 0), ("1", 1), (None, 1)):
            line = "" if reported is None else f"util_cpu_caps.has_avx512f = {reported}"
            with self.subTest(reported=reported), tempfile.TemporaryDirectory() as directory:
                later = Path(directory) / "later-steps"
                script = (". ./scripts/windows-vulkan-drivers.ps1; Disable-DriverAvx512 "
                          f"{{ '{line}'; \"started with $env:GALLIUM_OVERRIDE_CPU_CAPS\" > '{directory}/driver' }}")
                run = subprocess.run(["pwsh", "-NoProfile", "-Command", script], cwd=ROOT, text=True,
                                     env=dict(os.environ, GITHUB_ENV=str(later)), capture_output=True)
                self.assertEqual(status, run.returncode, run.stderr)
                self.assertEqual("started with avx", (Path(directory) / "driver").read_text(encoding="utf-8").strip())
                self.assertEqual("GALLIUM_OVERRIDE_CPU_CAPS=avx", later.read_text(encoding="utf-8").strip())

    def test_the_leg_reads_the_layer_pin_of_the_window_system_probe(self):
        probe = "native/probes/window-system/setup-windows.ps1"
        script = (f". ./scripts/windows-vulkan-drivers.ps1; "
                  f"Get-PinnedDownload (Resolve-Path {probe}).ProviderPath 'vulkan-sdk.exe' | ConvertTo-Json")
        run = subprocess.run(["pwsh", "-NoProfile", "-Command", script], cwd=ROOT, capture_output=True, text=True,
                             check=True)
        pinned = json.loads(run.stdout)
        text = (ROOT / probe).read_text(encoding="utf-8")
        self.assertRegex(pinned["Uri"], r"^https://sdk\.lunarg\.com/.+/vulkansdk-windows-X64-[\d.]+\.exe$")
        self.assertRegex(pinned["Sha256"], r"^[0-9a-f]{64}$")
        self.assertIn(f"'{pinned['Uri']}' `\n    'vulkan-sdk.exe' '{pinned['Sha256']}'", text)


STUB_DOTNET = """#!{python}
import json, pathlib, shutil, sys
pathlib.Path("dotnet-args.json").write_text(json.dumps(sys.argv[1:]))
name = next(value.split("LogFileName=", 1)[1] for value in sys.argv if value.startswith("trx;"))
shutil.copy("fixture.trx", pathlib.Path("TestResults") / name)
print(pathlib.Path("device-line").read_text(), end="")
"""


class SuiteStepTests(unittest.TestCase):
    """The native branch of the suite step, run as the workflow writes it, with a stub for dotnet."""

    def run_suite_step(self, entry, names, root):
        """Returns the step's exit status and the vstest filter it passed."""
        (root / "scripts").symlink_to(ROOT / "scripts")
        ET.ElementTree(results("renderer", names)).write(root / "fixture.trx")
        stub = root / "bin/dotnet"
        stub.parent.mkdir()
        stub.write_text(STUB_DOTNET.format(python=sys.executable), encoding="utf-8")
        stub.chmod(0o755)
        suite = step("Run test suite")
        env = dict(os.environ, PATH=f"{stub.parent}{os.pathsep}{os.environ['PATH']}", PYTHONDONTWRITEBYTECODE="1")
        for name in ("KE_NATIVE_RENDER_TESTS", "KE_TEST_SHARD", "KE_TEST_LEG", "KE_GRAPHICS_BACKEND"):
            expression = re.search(rf"^          {name}: \$\{{\{{ (.+?) \}}\}}$", suite, re.MULTILINE)[1]
            env[name] = str(evaluate(expression, matrix_context(entry)))
        run = subprocess.run(["bash", "--noprofile", "--norc", "-eo", "pipefail", "-c", block(suite)], cwd=root, env=env,
                             capture_output=True, text=True)
        arguments = json.loads((root / "dotnet-args.json").read_text(encoding="utf-8"))
        return run, arguments[arguments.index("--filter") + 1]

    def planned_filter(self, *arguments):
        return subprocess.check_output([sys.executable, "-B", str(ROOT / "scripts/gpu-test-shards.py"),
                                        "native-renderer-filter", *arguments], text=True).strip()

    def test_a_windows_part_runs_its_part_and_checks_it_against_the_windows_roster(self):
        [entry] = [entry for entry in renderer_entries()
                   if (entry["leg"], entry["shard"]) == ("windows-vulkan-native", "vulkan-1")]
        omitted, *names = sorted(row for row in REQUIRED_TEST_GATE["REQUIRED"]["windows-vulkan-native-renderer"]
                                 if PLAN["native_renderer_part"](row) == "vulkan-1")
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            shutil.copytree(ROOT / "native/scripts", root / "native/scripts")
            checker = root / "native/scripts/check-required-tests.py"
            roster = 'REQUIRED["windows-vulkan-native-renderer"] = REQUIRED["vulkan-native-renderer"]\n'
            text = checker.read_text(encoding="utf-8")
            self.assertIn(roster, text)
            # One row Windows leaves out, so only the Windows roster accepts this receipt.
            checker.write_text(text.replace(
                roster, f'REQUIRED["windows-vulkan-native-renderer"] = REQUIRED["vulkan-native-renderer"] - '
                        f'{{{omitted!r}}}\n'), encoding="utf-8")
            (root / "device-line").write_text(provider_part(root), encoding="utf-8")
            run, passed = self.run_suite_step(entry, names, root)
        self.assertEqual(0, run.returncode, run.stderr)
        self.assertEqual(self.planned_filter("vulkan-native", "vulkan-1"), passed)

    def test_the_metal_entry_runs_and_checks_the_whole_roster(self):
        [entry] = [entry for entry in renderer_entries() if entry["leg"] == "metal-native"]
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "native").symlink_to(ROOT / "native")
            (root / "device-line").write_text("", encoding="utf-8")
            run, passed = self.run_suite_step(entry, sorted(REQUIRED_TEST_GATE["REQUIRED"]["metal-native-renderer"]),
                                              root)
        self.assertEqual(0, run.returncode, run.stderr)
        self.assertEqual(self.planned_filter("metal-native"), passed)


class JobConditionTests(unittest.TestCase):
    def test_only_a_renderer_entry_without_its_own_library_takes_the_host_stage(self):
        lines = re.search(r"PHYSICS_STAGE_REQUIRED: >-\n((?:        .+\n)+)", WORKFLOW)[1]
        expression = " ".join(lines.split()).removeprefix("${{").removesuffix("}}")
        for entry in renderer_entries():
            with self.subTest(leg=entry["leg"], part=entry["shard"]):
                self.assertEqual(entry["leg"] == "windows-vulkan-native",
                                 evaluate(expression, matrix_context(entry)))

    def test_the_combined_receipt_check_runs_for_every_sharded_renderer_leg(self):
        job = WORKFLOW.split("\n  gpu-native-renderer-receipt:\n", 1)[1].split("\n  gpu-vulkan-sync:", 1)[0]
        condition = re.search(r"^    if: (.+)$", job, re.MULTILINE)[1]
        # Without a status function GitHub skips the job once a part has failed.
        self.assertIn("always()", condition)
        self.assertIn("native_sharded: ${{ steps.pick.outputs.native-sharded }}", WORKFLOW)
        sharded = json.dumps(planned()["native-sharded"])
        for label, legs, outputs, runs in (
            ("sharded legs", "success", sharded, True),
            ("no sharded leg", "success", "[]", False),
            ("no plan", "failure", sharded, False),
        ):
            with self.subTest(label=label):
                self.assertEqual(runs, evaluate(condition, {"needs.legs.result": legs,
                                                            "needs.legs.outputs.native_sharded": outputs}))

    def test_product_ci_accepts_a_skipped_receipt_only_for_an_event_without_renderer_rows(self):
        job = WORKFLOW.split("\n  gpu-native-renderer-receipt:\n", 1)[1]
        receipt = "GPU / " + re.search(r"^    name: (.+)$", job, re.MULTILINE)[1]
        for event, renderer, rows in (("pull_request", "managed", False), ("merge_group", "managed", False),
                                      ("push", "managed", False), ("workflow_dispatch", "both", True)):
            with self.subTest(event=event):
                self.assertEqual(rows, planned(renderer, event)["native-sharded"] != [])
                self.assertEqual(rows, receipt not in ROUTES["full_non_test_skips"](event))


if __name__ == "__main__":
    unittest.main()
