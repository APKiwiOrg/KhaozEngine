"""Every packed window cell but the two Windows ones also starts on the engine's own window host and backend."""

from contextlib import redirect_stderr, redirect_stdout
from copy import deepcopy
import importlib
from io import StringIO
import json
import os
from pathlib import Path
import runpy
import shlex
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import packed_gpu_stock_window as stock_window
from packed_gpu_assets import CellRefusal, LIBRARIES, read_json
from packed_gpu_gate_cells import opened, stock, write
from packed_gpu_gate_workflows import Document
from packed_gpu_stock_window import SCENARIO, SKIPPED, check_stock_window, check_system
from packed_gpu_window import PROFILES, WINDOW_HOSTS

CELL = importlib.import_module("run-packed-gpu-cell")
FIXTURE = runpy.run_path(str(Path(__file__).with_name("packed-gpu-window.test.py")))
WINDOWS = {"win32-lavapipe", "win32-swiftshader"}
LAUNCH = "KE_PACKED_WINDOW_LAUNCH"
LAST_STEP = "Test: every window cell started on the engine defaults or skips it by name"


class StockWindowTests(unittest.TestCase):
    def setUp(self):
        self.receipts = FIXTURE["WindowReceiptTests"]()
        self.receipts.setUp()
        self.addCleanup(self.receipts.doCleanups)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.work = Path(directory.name).resolve()

    def fixture(self, name):
        report, (profile, session, images, version, abi, image, digest, log, _) = self.receipts.fixture(name)
        stock(report)
        report["packed"]["window"]["environment"] = {LAUNCH: session["launch"], "KE_VULKAN_VALIDATION": "sync"}
        return report, (profile, session, images, version, abi, image, digest, log)

    def refusal(self, reason, action):
        with self.assertRaises(CellRefusal) as failure:
            action()
        self.assertEqual(reason, failure.exception.reason, failure.exception.identifiers)
        return failure.exception.identifiers

    def test_a_receipt_is_refused_for_every_default_that_is_not_the_engines(self):
        window, started = ("packed", "window"), ("started",)
        environment = window + ("environment",)
        for name in PROFILES.keys() - WINDOWS:
            api = "Metal" if name == "cocoa" else "Vulkan"
            library = f"KhaozEngine.Gpu.{api}.Internal."
            report, expected = self.fixture(name)
            check_stock_window(report, 0, *expected)
            for reason, path, value in (
                    ("WINDOW_HOST", window, report["packed"]["window"] | opened("silk")),
                    ("WINDOW_HOST", window + ("windowHost",), None),
                    ("WINDOW_ROUTE", window + ("windowRoute",), "borrowed-handles"),
                    ("STOCK_DEFAULT", started + ("provider", "type"), f"{library}{api}BackendProvider"),
                    ("STOCK_DEFAULT", started + ("device", "type"), f"{library}{api}GpuDevice"),
                    ("STOCK_DEFAULT", started + ("selectionSource",), "EnvironmentOverride"),
                    ("STOCK_DEFAULT", ("pin",), api.lower() + "-native"),
                    ("STOCK_VARIABLE", environment + ("KE_WINDOW_PROVIDER",), "native"),
                    ("STOCK_VARIABLE", environment + ("KE_WINDOW_PROVIDER",), ""),
                    ("STOCK_VARIABLE", environment + ("KE_GRAPHICS_BACKEND",), api.lower() + "-native"),
                    ("STOCK_VARIABLE", environment + ("KE_GRAPHICS_BACKEND",), ""),
                    ("STOCK_ENVIRONMENT", environment, None),
                    ("STOCK_ENVIRONMENT", environment + (LAUNCH,), "previous-launch"),
                    ("WINDOW_SESSION", started + ("windowKind",), None),
                    ("WINDOW_FRAMES", window + ("frames",), []),
                    ("WINDOW_MODE", window + ("displayedPresentation",), "displayed")):
                changed = deepcopy(report)
                target = changed
                for key in path[:-1]:
                    target = target[key]
                target[path[-1]] = value
                with self.subTest(profile=name, path=path, value=value):
                    self.refusal(reason, lambda: check_stock_window(changed, 0, *expected))

    def test_a_player_that_failed_is_refused_with_what_it_wrote(self):
        opened_device = "KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuWindowDevice"
        for refusal in (dict(family="NativeWindowException", reason="LibraryUnavailable"),
                        dict(family="StockDefault", device="KhaozEngine.Gpu.Vulkan.Internal.VulkanGpuDevice")):
            report, expected = self.fixture("linux-x64-x11")
            report["packed"]["window"] = None
            report.update(started=None, refusal=refusal)
            with self.subTest(family=refusal["family"]):
                found = self.refusal("PLAYER_EXIT", lambda: check_stock_window(report, 2, *expected))
                self.assertEqual(dict(actual=2, refusal=refusal), found)
        report, expected = self.fixture("linux-x64-x11")
        report["packed"]["window"].update(windowRoute="borrowed-handles", failure="InvalidOperationException")
        found = self.refusal("PLAYER_EXIT", lambda: check_stock_window(report, 1, *expected))
        self.assertEqual(("sdl", "borrowed-handles", "InvalidOperationException", opened_device),
                         tuple(found.get(key) for key in ("host", "route", "failure", "device")))

    def run_cell(self, name, change=lambda report: None):
        """Run a window cell whose player answers from fixtures and records the variables it was started with."""
        profile = PROFILES[name]
        pinned, (_, session, images, version, abi, image, digest, *_) = self.receipts.fixture(name)
        starts = {}

        def launch_env(_, env, upstream, host):
            env[LAUNCH] = f"launch-{len(starts)}"
            if host is not None:
                env["KE_WINDOW_PROVIDER"] = WINDOW_HOSTS[host]
            return dict(session, launch=env[LAUNCH]), images

        def play(command, *, env, **_):
            scenario, output = command[-3], command[-1]
            starts[scenario] = env
            report = deepcopy(pinned)
            if scenario == SCENARIO:
                stock(report)
            report["packed"]["window"].update(environment={key: value for key, value in env.items() if key.startswith(("KE_", "VK_"))})
            saved = read_json(output.parent / f"{scenario}-profile.json")["session"]
            report["packed"]["window"]["session"] = saved
            if scenario == SCENARIO:
                change(report)
            write(output, report)
            return SimpleNamespace(returncode=0)

        manifest = dict(abi=abi, version=version)
        args = SimpleNamespace(rid=profile.rid, mode="jit", window=name, refusals=None, publish_only=False,
                               work=self.work / name, feed=self.work / "feed", manifest=self.work / "feed/manifest.json")
        replaced = dict(read_feed=lambda *_: (manifest, {}, digest), runtime_only=lambda *_: Path("dotnet"),
                        build_cell=lambda *_: (self.work / "publish", image, "f" * 64),
                        subprocess=SimpleNamespace(run=play, STDOUT=None))
        if profile.kind != "Cocoa":
            replaced["window_launch_env"] = launch_env
        parent = dict(KE_GRAPHICS_BACKEND="direct3d11-native", KE_WINDOW_PROVIDER="silk", SYSTEMROOT="/windows")
        with patch.multiple(CELL, **replaced), patch.dict(os.environ, parent):
            CELL.run_cell(args)
        return starts, read_json(args.work / "evidence/cell.json"), (manifest, digest)

    def test_every_cell_but_the_two_windows_ones_starts_with_neither_variable(self):
        self.assertEqual(WINDOWS, set(SKIPPED))
        for name in PROFILES:
            with self.subTest(profile=name):
                starts, cell, _ = self.run_cell(name)
                if name in WINDOWS:
                    self.assertEqual(["window"], list(starts))
                    self.assertEqual({"skipped": SKIPPED[name]}, cell["stockWindow"])
                    continue
                self.assertEqual(["window", SCENARIO], list(starts))
                self.assertEqual({"exit": 0}, cell["stockWindow"])
                self.assertFalse(starts[SCENARIO].keys() & {"KE_GRAPHICS_BACKEND", "KE_WINDOW_PROVIDER"})
                self.assertEqual({"KE_GRAPHICS_BACKEND", "KE_WINDOW_PROVIDER"}, starts["window"].keys() - starts[SCENARIO].keys())
                self.assertNotEqual(starts["window"][LAUNCH], starts[SCENARIO][LAUNCH])

    def test_a_wrong_default_fails_the_cell_after_its_pinned_start_passed(self):
        for name, reason, change in (
                ("linux-x64-wayland", "WINDOW_HOST", lambda report: report["packed"]["window"].update(opened("silk"))),
                ("cocoa", "STOCK_DEFAULT", lambda report: report["started"]["provider"].update(
                    type="KhaozEngine.Gpu.Metal.Internal.MetalBackendProvider"))):
            with self.subTest(profile=name):
                self.refusal(reason, lambda: self.run_cell(name, change))
                self.assertFalse((self.work / name / "evidence/cell.json").exists())

    def test_a_cell_that_never_ran_the_start_is_refused(self):
        for rid in LIBRARIES:
            names = [name for name, profile in PROFILES.items() if profile.rid == rid]
            identity = [self.run_cell(name)[2] for name in names][0]

            def check():
                return check_system(self.work, rid, *identity)

            lines = check()
            self.assertEqual(names, [line.split(":")[0] for line in lines])
            for name, line in zip(names, lines, strict=True):
                evidence = self.work / name / "evidence"
                cell = read_json(evidence / "cell.json")
                ran, skipped = {"exit": 0}, {"skipped": SKIPPED["win32-lavapipe"]}
                self.assertEqual(name in WINDOWS, SKIPPED["win32-lavapipe"] in line)
                reason = "STOCK_WINDOW_SKIP" if name in WINDOWS else "STOCK_WINDOW_MISSING"
                for label, result in (("no record", None), ("other record", ran if name in WINDOWS else skipped),
                                      ("another reason", {"skipped": "No display."})):
                    with self.subTest(profile=name, cell=label):
                        write(evidence / "cell.json", cell | {"stockWindow": result})
                        self.assertEqual(name, self.refusal(reason, check)["profile"])
                (evidence / "cell.json").unlink()
                with self.subTest(profile=name, cell="missing"):
                    self.assertEqual(name, self.refusal(reason, check)["profile"])
                write(evidence / "cell.json", cell)
                if name in WINDOWS:
                    continue
                launch = evidence / f"{SCENARIO}-profile.json"
                record = read_json(launch)
                write(launch, record | {"profile": "win32-lavapipe"})
                with self.subTest(profile=name, launch="of another cell"):
                    self.assertEqual(name, self.refusal("WINDOW_PROFILE", check)["expected"])
                write(launch, record)
                receipt = evidence / f"{SCENARIO}.json"
                original = receipt.read_text()
                write(receipt, read_json(evidence / "window.json"))
                with self.subTest(profile=name, receipt="the pinned one"):
                    self.refusal("STOCK_VARIABLE", check)
                receipt.unlink()
                with self.subTest(profile=name, receipt="missing"):
                    self.refusal("PLAYER_RECEIPT", check)
                receipt.write_text(original)
            check()

    def test_the_command_reports_each_cell_and_fails_when_one_is_missing(self):
        name = "cocoa"
        _, _, (manifest, digest) = self.run_cell(name)
        arguments = ["check", str(self.work), str(self.work / "feed"), PROFILES[name].rid]
        for present, code in ((True, 0), (False, 22)):
            if not present:
                (self.work / name / "evidence/cell.json").unlink()
            output, errors = StringIO(), StringIO()
            with (patch.object(stock_window, "read_feed", lambda *_: (manifest, {}, digest)), patch.object(sys, "argv", arguments),
                  redirect_stdout(output), redirect_stderr(errors)):
                self.assertEqual(code, stock_window.main())
            if present:
                self.assertIn("pending-physical-witness", output.getvalue())
            else:
                self.assertEqual("STOCK_WINDOW_MISSING", json.loads(errors.getvalue())["reason"])

    def test_every_hosted_window_job_ends_with_that_command(self):
        roster = runpy.run_path(str(Path(__file__).with_name("packed-gpu-gate-roster.test.py")))
        jobs = [job for job in roster["jobs"](roster["PACKED"]) if "/ gpu-packed-" in job.name and job.runner]
        tests = {job.name: [(step.name, step.runs) for step in job.steps
                            if step.runs is not False and (step.name or "").startswith("Test: ")] for job in jobs}
        windows = {name for name in tests if name.endswith("packed window profiles")}
        self.assertEqual(len(LIBRARIES), len(windows))
        for name, steps in tests.items():
            with self.subTest(job=name):
                if name in windows:
                    self.assertEqual((LAST_STEP, True), steps[-1])
                else:
                    self.assertNotIn(LAST_STEP, dict(steps))
        workflow = "gpu-packed-cell.yml"
        steps = Document(workflow, roster["WORKFLOWS"][workflow]).read()["jobs"]["packed"]["steps"]
        step, = [step for step in steps if step.get("name") == LAST_STEP]
        # Only `shell: bash` sets pipefail, without which tee hides the refusal.
        self.assertEqual({"name", "if", "shell", "run"}, step.keys())
        self.assertEqual("bash", step["shell"])
        self.assertEqual(["python", "-B", "scripts/packed_gpu_stock_window.py", "$KE_PACKED_WORK", "$KE_PACKED_FEED",
                          "$KE_PACKED_RID", "|", "tee", "-a", "$GITHUB_STEP_SUMMARY"], shlex.split(step["run"]))


if __name__ == "__main__":
    unittest.main()
