import contextlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from threading import Event
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import windows_water_comparison as comparison


def write_trx(path, outcomes, summary="Completed"):
    root = ET.Element(comparison.TRX + "TestRun")
    definitions = ET.SubElement(root, comparison.TRX + "TestDefinitions")
    results = ET.SubElement(root, comparison.TRX + "Results")
    for index, (method, outcome) in enumerate(outcomes.items()):
        identity = str(index)
        unit = ET.SubElement(definitions, comparison.TRX + "UnitTest", id=identity)
        class_name, name = method.rsplit(".", 1)
        ET.SubElement(unit, comparison.TRX + "TestMethod", className=class_name, name=name,
                      codeBase=r"D:\tests\KhaozEngine.Render.Tests.dll")
        ET.SubElement(results, comparison.TRX + "UnitTestResult", testId=identity, outcome=outcome, testName=name)
    summary_node = ET.SubElement(root, comparison.TRX + "ResultSummary", outcome=summary)
    ET.SubElement(summary_node, comparison.TRX + "Counters", aborted="1" if summary == "Aborted" else "0")
    ET.ElementTree(root).write(path, encoding="utf-8")


def fake_host(plan, args):
    folder = Path(args[args.index("--results-directory") + 1])
    state = json.loads(Path(plan).read_text())[folder.name]
    keys = ("KE_GRAPHICS_BACKEND", "KE_RENDERER", "KE_VULKAN_TEST_PROVIDER", "KE_NATIVE_TESTS",
            "KE_VULKAN_SUITE_EVIDENCE", "KE_GOLDEN_EVIDENCE_DIR", "KE_POOL_WATCH_DIR", "GALLIUM_OVERRIDE_CPU_CAPS",
            "GALLIUM_DUMP_CPU", "KE_VULKAN_PIPELINE_CACHE", "MESA_SHADER_CACHE_DISABLE")
    (folder / "host.json").write_text(json.dumps({"pid": os.getpid(), "args": args,
                                                  "env": {key: os.environ.get(key) for key in keys}}))
    if state == "hang":
        Event().wait()
    if state == "crash":
        write_trx(folder / "water.trx", dict.fromkeys(comparison.METHODS, "Failed"), "Aborted")
        return 1
    override = os.environ.get("GALLIUM_OVERRIDE_CPU_CAPS") == "avx" and state != "override ignored"
    if state == "red without avx512":
        override = True
    for feature in comparison.CAPS:
        print(f"util_cpu_caps.has_{feature} = {int(not override or feature in ('avx2', 'f16c'))}")
    outcomes = dict.fromkeys(comparison.METHODS, "Passed")
    if state in ("red", "other red", "red without avx512"):
        failed_method = comparison.METHODS[1] if state == "other red" else comparison.METHODS[0]
        outcomes[failed_method] = "Failed"
    red = "Failed" in outcomes.values()
    write_trx(folder / "water.trx", outcomes, "Failed" if red else "Completed")
    return int(red)


class ControlTimesOut(subprocess.Popen):
    def __init__(self, args, **kwargs):
        self.timeout_pending = ("--results-directory" in args
                                and Path(args[args.index("--results-directory") + 1]).name == "control")
        super().__init__(args, **kwargs)

    def wait(self, timeout=None):
        if self.timeout_pending:
            self.timeout_pending = False
            raise subprocess.TimeoutExpired(self.args, timeout)
        return super().wait(timeout)


class WindowsWaterComparisonTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve()
        self.results = self.root / "suite"
        self.results.mkdir()
        self.settings = self.root / "suite-settings.json"
        self.evidence = self.root / "golden-evidence"
        self.original = self.evidence / "water-optics-Triangles2-original"
        self.original.mkdir(parents=True)
        (self.original / "failed.png").write_bytes(b"existing evidence")

    def gate(self, suite_exit, outcomes):
        write_trx(self.results / "suite.trx", outcomes)
        return comparison.arm_comparison(suite_exit, self.results, self.settings)

    def test_green_suite_does_not_arm_comparison(self):
        self.assertFalse(self.gate(0, dict.fromkeys(comparison.METHODS, "Passed")))
        self.assertFalse(self.settings.exists())

    def test_failure_of_other_test_in_water_class_does_not_arm_comparison(self):
        self.assertFalse(self.gate(1, {f"{comparison.CLASS}.AgedMode2FullSceneMatchesFreshScene": "Failed"}))
        self.assertFalse(self.settings.exists())

    def test_either_water_failure_arms_only_a_failed_suite(self):
        for method in comparison.METHODS:
            with self.subTest(method=method):
                self.assertFalse(self.gate(0, {method: "Failed"}))
                self.assertTrue(self.gate(1, {method: "Failed"}))

    def run_trials(self, control, masked, *, native=False):
        plan = self.root / "plan.json"
        plan.write_text(json.dumps({"control": control, "avx512-off": masked}))
        settings = {"KE_GRAPHICS_BACKEND": "vulkan-native", "KE_RENDERER": "managed",
                    "KE_VULKAN_TEST_PROVIDER": "control", "KE_NATIVE_RENDER_TESTS": "1" if native else "",
                    "KE_VULKAN_SUITE_EVIDENCE": str(self.original), "KE_VULKAN_PIPELINE_CACHE": str(self.root / "cache"),
                    "MESA_SHADER_CACHE_DISABLE": "false", "GALLIUM_OVERRIDE_CPU_CAPS": "original",
                    "KE_TEST_EXTRA_ARGS": "-- RunConfiguration.MaxCpuCount=1 xUnit.ParallelizeTestCollections=false"}
        log = io.StringIO()
        with patch.dict(os.environ, settings):
            self.gate(1, {comparison.METHODS[0]: "Failed"})
        with patch.dict(os.environ, {"KE_RENDERER": "native", "GALLIUM_OVERRIDE_CPU_CAPS": "original"}), contextlib.redirect_stdout(log):
            comparison.compare(self.results, self.evidence, json.loads(self.settings.read_text()),
                               command=(sys.executable, "-B", __file__, "fake-host", str(plan)))
        evidence, = self.evidence.glob("water-2337-comparison-*")
        return evidence, json.loads((evidence / "comparison.json").read_text())

    def test_red_then_green_preserves_settings_and_keeps_evidence_separate(self):
        evidence, result = self.run_trials("red", "green")
        self.assertEqual("avx512_implicated", result["reading"])
        self.assertEqual(1, result["control"]["mesa_cpu_flags"]["avx512f"])
        self.assertEqual(0, result["avx512_off"]["mesa_cpu_flags"]["avx512f"])
        control, masked = [json.loads((evidence / arm / "host.json").read_text()) for arm in ("control", "avx512-off")]
        self.assertNotEqual(control["pid"], masked["pid"])
        for arm, override in ((control, "original"), (masked, "avx")):
            environment = arm["env"]
            self.assertEqual(("vulkan-native", "managed", "control", override),
                             tuple(environment[key] for key in ("KE_GRAPHICS_BACKEND", "KE_RENDERER",
                                                                 "KE_VULKAN_TEST_PROVIDER", "GALLIUM_OVERRIDE_CPU_CAPS")))
            self.assertEqual("off", environment["KE_VULKAN_PIPELINE_CACHE"])
            self.assertEqual("true", environment["MESA_SHADER_CACHE_DISABLE"])
            self.assertEqual("true", environment["GALLIUM_DUMP_CPU"])
            self.assertIn("xUnit.ParallelizeTestCollections=false", arm["args"])
            names = arm["args"][arm["args"].index("--filter") + 1].split("|")
            self.assertEqual(list(comparison.METHODS), [name.split("=", 1)[1] for name in names])
        for key in ("KE_VULKAN_SUITE_EVIDENCE", "KE_GOLDEN_EVIDENCE_DIR", "KE_POOL_WATCH_DIR"):
            self.assertTrue(Path(control["env"][key]).is_relative_to(evidence / "control"))
            self.assertTrue(Path(masked["env"][key]).is_relative_to(evidence / "avx512-off"))
        self.assertEqual(b"existing evidence", (self.original / "failed.png").read_bytes())

    def test_red_then_red_with_the_same_failure_excludes_avx512_requirement(self):
        evidence, result = self.run_trials("red", "red", native=True)
        self.assertEqual("avx512_not_required", result["reading"])
        for arm in ("control", "avx512-off"):
            host = json.loads((evidence / arm / "host.json").read_text())
            self.assertEqual("1", host["env"]["KE_NATIVE_TESTS"])
            self.assertIsNone(host["env"]["KE_VULKAN_SUITE_EVIDENCE"])
            self.assertNotIn("xUnit.ParallelizeTestCollections=false", host["args"])

    def test_a_red_control_without_avx512_answers_by_itself(self):
        for masked in ("green", "crash"):
            with self.subTest(masked=masked):
                shutil.rmtree(self.evidence)
                self.original.mkdir(parents=True)
                _, result = self.run_trials("red without avx512", masked)
                self.assertEqual("without_avx512", result["reading"])

    def test_control_green_leaves_comparison_inconclusive(self):
        _, result = self.run_trials("green", "red")
        self.assertEqual("control_green", result["reading"])

    def test_two_different_failures_leave_comparison_inconclusive(self):
        _, result = self.run_trials("red", "other red")
        self.assertEqual("different_failure", result["reading"])

    def test_unconfirmed_override_leaves_comparison_inconclusive(self):
        _, result = self.run_trials("red", "override ignored")
        self.assertEqual("cpu_unconfirmed", result["reading"])

    def test_control_timeout_is_bounded_and_other_arm_still_runs(self):
        with patch.object(comparison.subprocess, "Popen", ControlTimesOut):
            _, result = self.run_trials("hang", "green")
        self.assertEqual("timed out", result["control"]["process_status"])
        self.assertEqual("green", result["avx512_off"]["outcome"])
        self.assertEqual("incomplete", result["reading"])

    def test_aborted_host_cannot_be_counted_as_a_red_water_result(self):
        _, result = self.run_trials("red", "crash")
        self.assertEqual("incomplete", result["avx512_off"]["outcome"])
        self.assertEqual("incomplete", result["reading"])


if __name__ == "__main__":
    if sys.argv[1:2] == ["fake-host"]:
        sys.exit(fake_host(sys.argv[2], sys.argv[3:]))
    unittest.main()
