"""Offline checks of the workflow lines that run the native renderer in CI."""

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "native/scripts"))
from test_native_ci import REQUIRED_TEST_GATE

WORKFLOW = (ROOT / ".github/workflows/cross-platform-gpu.yml").read_text(encoding="utf-8")


def planned(renderer="native"):
    """The planner's outputs for a dispatch over the workflow's own leg table."""
    table = WORKFLOW.split("          all='", 1)[1].split("'\n", 1)[0]
    env = dict(os.environ, EVENT="workflow_dispatch", RENDERER=renderer, BAKE="false", RENDER_FILTER="",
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
    return eval(re.sub(r"!(?!=)", " not ", python).strip(), {"__builtins__": {}})


def matrix_context(entry):
    return {f"matrix.{name}": value for name, value in entry.items()}


def step(name):
    """One step of the workflow, from its name to the next step."""
    return WORKFLOW.split(f"      - name: {name}\n", 1)[1].split("\n      - ", 1)[0]


def block(text):
    return textwrap.dedent(text.split("        run: |\n", 1)[1])


def roster_asserts_an_armed_layer(suite):
    asserting = set()
    for path in (ROOT / "KhaozEngine.Render.Tests/Gpu").glob("*.cs"):
        source = path.read_text(encoding="utf-8-sig")
        if "ValidationState.Armed" in source:
            asserting.update(re.findall(r"\bclass (\w+)", source))
    return any(row.split("(", 1)[0].split(".")[-2] in asserting for row in REQUIRED_TEST_GATE["REQUIRED"][suite])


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
    def test_the_windows_step_asks_for_the_layer_only_when_the_entry_is_armed(self):
        prepare = step("Prepare the Windows Vulkan provider")
        self.assertIn("VALIDATION: ${{ env.VULKAN_VALIDATION_ARMED }}", prepare)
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


if __name__ == "__main__":
    unittest.main()
