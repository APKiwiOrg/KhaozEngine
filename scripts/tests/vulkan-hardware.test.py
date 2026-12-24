"""Check who may spend paid T4 minutes on the C++ Vulkan run, and that a rehearsal never passes for one."""

from dataclasses import replace
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
from vulkan_hardware_bundle import gpu_facts, remaining, split
from vulkan_hardware_host import Bundle, Ending, environment, launch
from vulkan_hardware_memory import LinuxTree
from vulkan_hardware_plan import (BY_CATEGORY, GRID_URL, HARDWARE, KNOWN_RED, OTHER_MODES, REHEARSAL, STAGES, SYSTEMS,
                                  WATCHED, AdmissionRefusal, Run, admit, matrix_row, open_issues, runs,
                                  stage_minutes)
from vulkan_hardware_run import Session, adapter_problems, run_tests, run_window, share, stage, unrecorded
from vulkan_hardware_verdict import ARTIFACTS, CPP, EXPECTED, SHARED, verdict

WORKFLOWS = ROOT / ".github/workflows"
PAID = (WORKFLOWS / "gpu-hosted-bench.yml").read_text()
FREE = {name: (WORKFLOWS / f"cpp-vulkan-{name}.yml").read_text() for name in ("prepare", "rehearsal")}
FREE_RUNNERS = {"ubuntu-22.04", "ubuntu-24.04", "windows-2022"}
DISPATCH = {**OTHER_MODES, "WORKFLOW_EVENT": "workflow_dispatch", "WORKFLOW_RUN_ATTEMPT": "1",
            "WORKFLOW_REF": "refs/heads/main", "TESTED_REF": "a" * 40,
            "CPP_VULKAN_PRODUCT_RUN": "51406569792", "CPP_VULKAN_SYSTEMS": "both"}
T4 = {"name": "Tesla T4", "vendor": 0x10DE, "driver_id": 4, "driver_name": "NVIDIA", "driver_info": "596.86",
      "driver_version": 2500100096}
LLVMPIPE = {"name": "llvmpipe (LLVM 20.1.2, 256 bits)", "vendor": 0x10005, "driver_id": 13, "driver_name": "llvmpipe",
            "driver_info": "Mesa 25.2.8", "driver_version": 1}
DIGEST = "b" * 64


def jobs(workflow):
    return dict(re.findall(r"^  ([\w-]+):\n(.*?)(?=^  [\w-]+:\n|\Z)", workflow.split("\njobs:\n", 1)[1], re.M | re.S))


def steps(job):
    """Split a job into its steps, without the comments and blank lines between them."""
    body = "".join(line for line in job.split("    steps:\n", 1)[1].splitlines(True)
                   if line.strip() and not line.lstrip().startswith("#"))
    return re.split(r"(?=^      - )", body, flags=re.M)[1:]


class AdmissionTests(unittest.TestCase):
    def test_a_dispatch_from_main_gets_only_the_chosen_systems(self):
        for choice, systems in (("linux", ["linux"]), ("windows", ["windows"]), ("both", ["linux", "windows"])):
            with self.subTest(choice=choice):
                self.assertEqual(admit({**DISPATCH, "CPP_VULKAN_SYSTEMS": choice}), systems)

    def test_every_other_dispatch_is_refused_before_a_paid_runner(self):
        broken = [("RERUN", "WORKFLOW_RUN_ATTEMPT", "2"), ("EVENT", "WORKFLOW_EVENT", "push"),
                  ("WORKFLOW_REF", "WORKFLOW_REF", "refs/heads/topic"),
                  ("COMMIT", "TESTED_REF", "main"), ("PRODUCT_RUN", "CPP_VULKAN_PRODUCT_RUN", ""),
                  ("SYSTEMS", "CPP_VULKAN_SYSTEMS", "none")]
        broken += [("MIXED_MODES", name, "other") for name in OTHER_MODES]
        for reason, name, value in broken:
            with self.subTest(name=name), self.assertRaises(AdmissionRefusal) as refusal:
                admit({**DISPATCH, name: value})
            self.assertEqual(refusal.exception.reason, reason)


class WorkflowTests(unittest.TestCase):
    def test_admission_sees_every_input_of_the_other_modes(self):
        declared = PAID.split("    inputs:\n", 1)[1].split("\npermissions:", 1)[0]
        inputs = dict(re.findall(r"^      ([\w-]+):\n((?:        .*\n)+)", declared + "\n", re.M))
        own = {"ref", "cpp-vulkan-systems", "cpp-vulkan-product-run"}
        defaults = {name.upper().replace("-", "_"): re.search(r"default: '?(.*?)'?$", body, re.M)[1]
                    for name, body in inputs.items() if name not in own}
        self.assertEqual(defaults, OTHER_MODES)
        admission = jobs(PAID)["cpp-vulkan-admission"]
        for name in inputs:
            self.assertIn("${{ inputs.%s }}" % name, admission)

    def test_the_other_modes_and_this_one_never_run_together(self):
        paid = jobs(PAID)
        self.assertIn("    if: inputs.cpp-vulkan-product-run == '' && inputs.cpp-vulkan-systems == 'none'\n", paid["legs"])
        for name in ("bench", "renderer-tooling-validation", "renderer-bench"):
            self.assertRegex(paid[name], r"\n?    needs: (legs|\[legs, renderer-tooling-validation\])\n")

    def test_only_a_first_dispatch_from_main_reaches_a_paid_machine(self):
        self.assertRegex(PAID, r"(?m)^on:\n  workflow_dispatch:\n    inputs:\n")
        self.assertEqual(re.findall(r"(?m)^  (\w+):", PAID.split("\non:\n", 1)[1].split("\npermissions:", 1)[0]),
                         ["workflow_dispatch"])
        job = jobs(PAID)["cpp-vulkan-hardware"]
        guard = re.search(r"(?m)^    if: >-\n((?:      .+\n)+)", job)[1]
        self.assertEqual(" ".join(guard.split()), "github.run_attempt == 1 && github.event_name == 'workflow_dispatch' && "
                                                  "github.ref == 'refs/heads/main' && github.repository == 'APKiwiOrg/KhaozEngine'")
        self.assertIn("    permissions: {}\n", job)
        self.assertNotRegex(job, r"secrets\.|github\.token|GH_TOKEN")

    def test_machine_dev_serves_this_mode_and_no_other(self):
        self.assertNotIn("machine/", PAID)
        self.assertEqual(matrix_row("linux", "77", "1")["runner"],
                         "machine/gpu=t4/cpu=4/tenancy=on_demand/regions=us-east-1/id=77-1-cpp-vulkan-linux")
        self.assertEqual(matrix_row("windows", "77", "1")["runner"], "gpu-t4-windows")
        runners = {name: re.search(r"(?m)^    runs-on: (.+)$", body)[1] for name, body in jobs(PAID).items()
                   if "    runs-on:" in body}
        self.assertEqual({name for name, runner in runners.items() if "matrix." in runner},
                         {"bench", "renderer-bench", "cpp-vulkan-hardware"})

    def test_the_paid_job_waits_for_the_free_ones_and_stays_under_the_cap(self):
        job = jobs(PAID)["cpp-vulkan-hardware"]
        self.assertIn("    needs: [cpp-vulkan-admission, cpp-vulkan-prepare]\n", job)
        cap = int(re.search(r"^    timeout-minutes: (\d+)$", job, re.M)[1])
        clock = int(re.search(r"begin hardware --minutes (\d+)$", job, re.M)[1])
        self.assertLessEqual(cap, 63)
        self.assertLess(clock, cap)
        for step in steps(job):
            self.assertRegex(step, r"(?m)^        (timeout-minutes: \d+|if: always\(\))$")
        self.assertNotRegex(job, r"dotnet (build|restore|test)|setup-dotnet|actions/checkout")

    def test_each_stage_has_its_own_step_with_room_for_its_runs(self):
        found = []
        for step in steps(jobs(PAID)["cpp-vulkan-hardware"]):
            name = re.search(r"^        run: \$\{\{ matrix\.tool \}\} (\w+)$", step, re.M)
            if name:
                found.append(name[1])
                self.assertGreater(int(re.search(r"timeout-minutes: (\d+)", step)[1]), stage_minutes(name[1]))
                self.assertEqual("steps.adapter.outcome == 'success'" in step, name[1] != "adapter")
        self.assertEqual(tuple(found), STAGES)

    def test_the_rehearsal_names_free_runners_only(self):
        for name, workflow in FREE.items():
            with self.subTest(workflow=name):
                self.assertNotRegex(workflow, r"gpu-t4|machine/|self-hosted")
                self.assertNotIn("gpu-hosted-bench.yml@", workflow)
                runners = re.findall(r"^ +(?:runs-on|runner): (.+)$", workflow, re.M)
                named = {label for runner in runners for label in re.findall(r"[a-z]+-\d{2}[\d.]*", runner)}
                self.assertLessEqual(named, FREE_RUNNERS)
                for runner in runners:
                    self.assertRegex(runner, r"^(ubuntu-2[24]\.04|windows-2022|\$\{\{ matrix\.runner \}\}|"
                                             r"\$\{\{ matrix\.system == 'windows' && 'windows-2022' \|\| 'ubuntu-22\.04' \}\})$")

    def test_the_rehearsal_runs_the_steps_of_the_paid_job(self):
        paid, free = (steps(jobs(PAID)["cpp-vulkan-hardware"]), steps(jobs(FREE["rehearsal"])["rehearsal"]))
        shared = [step for step in paid if not re.search(r"- name: (Install|Load only) ", step)]
        rehearsed = [step for step in free if not re.search(r"- name: Install ", step)]
        self.assertEqual(len(shared), len(rehearsed))
        for ours, theirs in zip(shared, rehearsed):
            ours = ours.replace(ARTIFACTS[HARDWARE], ARTIFACTS[REHEARSAL])
            ours = re.sub(r"begin hardware --minutes \d+", "begin", ours)
            self.assertEqual(ours, re.sub(r"begin rehearsal --minutes \d+", "begin", theirs))

    def test_the_rehearsal_uses_the_paths_of_the_paid_machines(self):
        for system in SYSTEMS:
            row = matrix_row(system)
            for key in ("shell", "root", "tool"):
                self.assertIn(f"            {key}: {row[key]}\n", FREE["rehearsal"])

    def test_both_modes_install_the_same_windows_driver(self):
        self.assertIn(f"          GRID_URL: {GRID_URL}\n", jobs(PAID)["bench"])


class AdapterTests(unittest.TestCase):
    def test_only_the_expected_driver_passes(self):
        for kind, device, problems in (
                (HARDWARE, T4, []), (REHEARSAL, LLVMPIPE, []),
                (HARDWARE, LLVMPIPE, ["ADAPTER_MISMATCH"]), (REHEARSAL, T4, ["ADAPTER_MISMATCH"]),
                # The open NVK driver reports NVIDIA's vendor ID too.
                (HARDWARE, {**T4, "driver_id": 18}, ["ADAPTER_MISMATCH"]),
                (HARDWARE, {**LLVMPIPE, "name": "NVIDIA Tesla T4"}, ["ADAPTER_MISMATCH"]),
                (HARDWARE, {**T4, "driver_info": ""}, ["DRIVER_VERSION_MISSING"])):
            with self.subTest(kind=kind, device=device):
                self.assertEqual(adapter_problems(device, kind), problems)


class MachineTests(unittest.TestCase):
    """Runs against an unpacked bundle whose test process is replaced by its recorded evidence."""

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        run = {"stage": "rings", "name": "render", "minutes": 4, "kind": "tests", "assembly": "KhaozEngine.Render.Tests",
               "selection": "FullyQualifiedName~Ring", "provider": "candidate", "validation": "strict",
               "loader": "audit", "golden": "", "systems": ["linux"]}
        facts = {"system": "linux", "audit": "audit.so", "runs": [run], "qualification": {"sha256": DIGEST}}
        (self.root / "bundle.json").write_text(json.dumps(facts))
        (self.root / "discovery").mkdir()
        self.case = ["KhaozEngine.Render.Tests", "Tests.Ring", "Tests.Ring", "00000000-0000-0000-0000-000000000001"]
        (self.root / "discovery/rings-render.jsonl").write_text(json.dumps(self.case) + "\n")
        self.bundle = Bundle(self.root)
        self.session = Session(self.bundle)
        self.session.state = {"kind": HARDWARE, "deadline": 1e12, "stopped": None, "adapter": None, "validation": True}
        self.session.save()

    def run_with(self, *, provider="CppVulkanProvider", device="CppGpuDevice", digest=DIGEST, adapter=T4,
                 ending=Ending("finished", 1, 900, 9000)):
        def launch(command, env, log, seconds, **options):
            if ending.how == "killed":
                return ending
            folder = Path(env["KE_VULKAN_SUITE_EVIDENCE"])
            (folder / "host.device.json").write_text(json.dumps(
                {"Provider": provider, "Device": device, "NativeSha256": digest}))
            (folder / "vulkan-1.jsonl").write_text(json.dumps({"kind": "device", **adapter}) + "\n")
            return ending

        with patch("vulkan_hardware_run.launch", launch):
            return run_tests(self.session, self.bundle.runs[0])

    def test_a_run_on_the_right_provider_library_and_driver_goes_on(self):
        self.assertEqual(self.run_with()["problems"], [])
        self.assertIsNone(self.session.state["stopped"])

    def test_a_substituted_provider_library_or_driver_stops_every_later_stage(self):
        for problem, evidence in (("PROVIDER_SUBSTITUTION", {"provider": "VulkanBackendProvider", "device": "VulkanGpuDevice"}),
                                  ("NATIVE_LIBRARY_SUBSTITUTION", {"digest": "c" * 64}),
                                  ("ADAPTER_MISMATCH", {"adapter": LLVMPIPE})):
            with self.subTest(problem=problem):
                self.setUp()
                self.assertEqual(self.run_with(**evidence)["problems"], [problem])
                self.assertEqual(stage(self.bundle, "rings"), 2)

    def test_a_killed_process_is_no_failed_test_and_the_next_stage_starts(self):
        record = self.run_with(ending=Ending("killed", -9, 13000, 1200))
        self.assertEqual((record["ended"], record["failed"], record["not_run"]), ("killed", [], [self.case[2]]))
        self.assertIsNone(self.session.state["stopped"])

    def test_a_process_that_ends_before_its_last_test_is_named_a_crash(self):
        self.assertEqual(self.run_with()["ended"], "crashed")

    def test_a_stage_without_time_left_is_dropped_by_name(self):
        self.session.state["deadline"] = 0
        record = run_tests(self.session, self.bundle.runs[0])
        self.assertEqual((record["ended"], record["not_run"]), ("dropped", [self.case[2]]))

    def test_a_new_gpu_class_lands_in_a_stage_or_under_a_named_exclusion(self):
        source = """namespace Tests.Gpu;
            public sealed class {0}
            {{
                [{1}]
                public void Draws() {{ }}
                [Fact]
                public void Headless() {{ }}
            }}
            """
        classes = {"RingGpuTests": "GpuFact", "NewPassGpuTests": "GpuTheory", "NewDeviceTests": "SomeNewDeviceFact(Id = 1)",
                   "MetalNewGpuTests": "GpuFact", "NewBenchGpuTests": "GpuFact", "SlowGpuTests": "GpuFact",
                   "HeadlessTests": "NativeFact"}
        for name, attribute in classes.items():
            (self.root / f"{name}.cs").write_text(source.format(name, attribute))
        rows = [["Render.Tests", f"Tests.Gpu.{name}.{method}", method, name] for name in classes
                for method in ("Draws", "Headless")]
        ordinary = [row for row in rows if row[3] != "SlowGpuTests"]
        taken = [row for row in rows if row[3] == "RingGpuTests"]
        rest, left = remaining(rows, ordinary, taken, gpu_facts(self.root))
        self.assertEqual([row[1] for row in rest], ["Tests.Gpu.NewPassGpuTests.Draws", "Tests.Gpu.NewDeviceTests.Draws"])
        self.assertEqual({name: [row[3] for row in found] for name, found in left.items() if found},
                         {"tests of other backends": ["MetalNewGpuTests"], "cost and bench": ["NewBenchGpuTests"],
                          BY_CATEGORY: ["SlowGpuTests"]})
        self.assertEqual([run.rest for run in runs("") if run.rest][-1], ".")

    def test_the_tests_leave_time_to_repeat_red_ones(self):
        self.session.state["deadline"] = time.time() + 300
        self.assertLess(share(self.session, self.bundle.runs[0], {}), 300 - 120)

    def test_a_long_run_deals_every_test_to_exactly_one_process(self):
        rows = [["Render.Tests", f"Tests.C{group}.Case{number}", f"{group}.{number}", str(number)]
                for group in range(5) for number in range(group + 1)]
        parts = split(replace(Run(**{**self.bundle.facts["runs"][0], "systems": ("linux",)}), parts=3), rows)
        self.assertEqual(sorted(row for _, dealt in parts for row in dealt), sorted(rows))
        self.assertEqual([len(dealt) for _, dealt in parts], [5, 5, 5])
        for part, dealt in parts:
            self.assertEqual({row[1].rpartition(".")[0] for row in dealt},
                             set(re.findall(r"FullyQualifiedName~(Tests\.C\d)\.", part.selection)))

    def test_a_window_refused_over_a_missing_extension_is_no_cpp_fault(self):
        refused = {"window": "", "failures": ["exit:1", "error:open"], "opened": False, "peak_mb": 1}
        crashed = {**refused, "failures": ["killed", "error:no receipt"]}
        managed = {"window": "", "failures": [], "opened": True, "peak_mb": 1}
        window = replace(self.bundle.runs[0], stage="window", name="smoke", kind="window")
        for offered, cpp, ended in ((False, refused, "unsupported"), (True, refused, "failed"), (None, refused, "failed"),
                                    (False, crashed, "failed")):
            with self.subTest(offered=offered, ended=ended):
                self.setUp()
                with patch("vulkan_hardware_run.surface_maintenance", lambda *_: offered), \
                        patch("vulkan_hardware_run.open_window", lambda session, run, provider, host, folder:
                              {**(managed if provider == "managed" else cpp), "window": f"{provider}-{host}"}):
                    record = run_window(self.session, window)
                self.assertEqual((record["ended"], len(record["failed"])), (ended, 0 if ended == "unsupported" else 2))

    def test_a_picture_without_a_reference_is_not_compared(self):
        reference = self.root / "evidence/goldens/reference-2/run.json"
        reference.parent.mkdir(parents=True)
        reference.write_text(json.dumps({"unfinished": ["Tests.Golden.Late"]}))
        compare = replace(self.bundle.runs[0], stage="goldens", name="compare-2", golden="compare")
        self.assertEqual(unrecorded(self.bundle, compare), ["Tests.Golden.Late"])

    def test_the_workflow_cannot_make_a_run_write_the_committed_goldens(self):
        with patch.dict("os.environ", {"KE_UPDATE_GOLDENS": "1", "KE_VULKAN_GOLDEN_RECORD": "1"}):
            env = environment(self.bundle, self.bundle.runs[0], HARDWARE)
        self.assertFalse({"KE_UPDATE_GOLDENS", "KE_VULKAN_GOLDEN_RECORD"} & set(env))


class MemoryTests(unittest.TestCase):
    def run_beside(self, free_mb, sleep):
        class Tree(LinuxTree):
            def free_mb(self):
                return free_mb

            def used_mb(self):
                return 700

            def kernel_kills(self):
                return 0

        with tempfile.TemporaryDirectory() as folder:
            return launch([sys.executable, "-c", f"import time; time.sleep({sleep})"], dict(os.environ),
                          Path(folder) / "log", 50, tree=Tree)

    def test_a_process_is_stopped_before_the_machine_runs_out_of_memory(self):
        self.assertEqual(self.run_beside(9000, 0)[:3], ("finished", 0, 700))
        self.assertEqual(self.run_beside(1000, 60).how, "killed")

    @unittest.skipUnless(sys.platform == "linux", "reads /proc")
    def test_the_memory_of_child_processes_counts(self):
        child = "block = bytearray(300 << 20); import time; time.sleep(1)"
        parent = f"import subprocess, sys; subprocess.run([sys.executable, '-c', {child!r}])"
        with tempfile.TemporaryDirectory() as folder:
            ending = launch([sys.executable, "-c", parent], dict(os.environ), Path(folder) / "log", 50)
        self.assertGreater(ending.peak_mb, 300)


class VerdictTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)

    def evidence(self, kind, *, system="linux", failed=(), not_run=(), repeat=None,
                 provider="candidate", watched=None, validation=(), ended="finished", passed=1,
                 open_issues=()):
        folder = self.folder / f"{ARTIFACTS[kind]}{system}"
        run = {"stage": "rings", "name": "render", "kind": "tests", "provider": provider}
        self.write(folder / "bundle.json", {
            "system": system, "runs": [run], "selected": {"rings/render": 2}, "left_out": {},
            "open_issues": list(open_issues),
            "source": {"commit": "a" * 40}, "qualification": {"sha256": DIGEST, "producer": {"run": 1}}})
        self.write(folder / "session.json", {"kind": kind, "stopped": None, "validation": True, "adapter": T4})
        rows = [{"test": test, "method": test, "reason": "differs"} for test in failed]
        self.write(folder / "rings/render/run.json", {
            "stage": "rings", "run": "render", "provider": provider, "ended": ended, "selected": 2,
            "outcomes": {"Passed": passed},
            "failed": rows, "not_run": list(not_run), "watched": watched or {},
            "validation_errors": [{"vuid": vuid, "method": "Tests.Ring"} for vuid in validation]})
        if repeat:
            self.write(folder / "recheck/rings-render/run.json", repeat)

    @staticmethod
    def write(path, record):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(record))

    def judge(self, kind, systems=("linux",)):
        return verdict(self.folder, kind, list(systems), ROOT)[0]

    def test_a_rehearsal_never_yields_a_hardware_receipt(self):
        self.evidence(REHEARSAL)
        rehearsal, hardware = self.judge(REHEARSAL), self.judge(HARDWARE)
        self.assertTrue(rehearsal["good"])
        self.assertFalse(hardware["good"])
        self.assertNotEqual(rehearsal["schema"], hardware["schema"])
        (self.folder / f"{ARTIFACTS[REHEARSAL]}linux").rename(self.folder / f"{ARTIFACTS[HARDWARE]}linux")
        self.assertFalse(self.judge(HARDWARE)["good"])

    def test_a_test_name_outside_the_windows_code_page_ends_no_command(self):
        self.evidence(REHEARSAL, failed=["Tests.Ring(poison: \u221e)"])
        command = [sys.executable, "-B", str(ROOT / "scripts/vulkan-hardware.py"), "verdict", REHEARSAL, '["linux"]',
                   str(self.folder), str(self.folder / "receipt.json")]
        ended = subprocess.run(command, env={**os.environ, "PYTHONIOENCODING": "cp1252", "GITHUB_STEP_SUMMARY": ""},
                               capture_output=True, check=False)
        self.assertEqual((ended.returncode, ended.stderr), (0, b""))

    def test_a_system_without_evidence_is_no_pass(self):
        self.evidence(HARDWARE)
        self.assertTrue(self.judge(HARDWARE)["good"])
        self.assertFalse(self.judge(HARDWARE, ("linux", "windows"))["good"])

    def test_a_dropped_test_is_no_pass(self):
        self.evidence(HARDWARE, not_run=["Tests.Ring"])
        self.assertFalse(self.judge(HARDWARE)["good"])

    def test_a_window_the_driver_cannot_offer_fails_a_hardware_run_only(self):
        for kind, ended, good in ((HARDWARE, "unsupported", False), (REHEARSAL, "unsupported", True),
                                  (REHEARSAL, "unavailable", False)):
            with self.subTest(kind=kind, ended=ended):
                self.evidence(kind, ended=ended, passed=0, not_run=["cpp-silk"])
                self.assertEqual(self.judge(kind)["good"], good)

    def test_a_red_test_that_software_shows_too_is_no_finding_about_the_driver(self):
        system, test = next(iter(KNOWN_RED))
        self.evidence(HARDWARE, system=system, failed=[test])
        self.assertTrue(self.judge(HARDWARE, (system,))["good"])
        self.evidence(HARDWARE, system=system, failed=[test, "Tests.Ring"])
        self.assertFalse(self.judge(HARDWARE, (system,))["good"])

    def test_a_validation_error_of_the_cpp_backend_alone_is_its_fault(self):
        for managed, conclusion in (([], CPP), (["VUID-1"], SHARED)):
            with self.subTest(managed=managed):
                self.evidence(HARDWARE, validation=["VUID-1"], repeat={
                    "failed": [], "validation_errors": [{"vuid": vuid, "method": "Tests.Ring"} for vuid in managed]})
                receipt = self.judge(HARDWARE)
                self.assertFalse(receipt["good"])
                self.assertEqual(receipt["systems"][0]["runs"][0]["validation"][0]["cause"], conclusion)

    def test_a_watched_failure_is_expected_only_while_the_commit_has_its_issue(self):
        name, issue = next(iter(WATCHED.items()))
        test = f"Tests.Skin.{name}"
        for open_issues, cause in (([issue], EXPECTED), ([], CPP)):
            with self.subTest(open_issues=open_issues):
                self.evidence(HARDWARE, failed=[test], watched={name: "Failed"}, open_issues=open_issues,
                              repeat={"failed": [], "passed": [test], "watched": {name: "Passed"}})
                receipt = self.judge(HARDWARE)
                self.assertFalse(receipt["good"])
                self.assertEqual(receipt["systems"][0]["runs"][0]["failed"][0]["cause"], cause)
                self.assertEqual(receipt["systems"][0]["watched"][name], {"issue": issue, "cpp": "failed", "managed": "passed"})

    def test_a_pass_of_the_watched_test_is_named_too(self):
        name = next(iter(WATCHED))
        self.evidence(HARDWARE, watched={name: "Passed"})
        receipt = self.judge(HARDWARE)
        self.assertTrue(receipt["good"])
        self.assertEqual(receipt["systems"][0]["watched"][name]["cpp"], "passed")

    def test_only_a_skin_upload_inside_the_shadow_pass_excuses_the_watched_failure(self):
        upload = "        _model.UploadSkinnedShadowSlots(cl);\n"
        shape = "class Scene3D\n{\n    void %s(IGpuCommandList cl)\n    {\n%s    }\n\n    void Other()\n    {\n%s    }\n}\n"
        for name, inside, after, found in (("RenderShadowDepthPass", upload, "", True),
                                           ("RenderShadowDepthPass", "", upload, False), ("Renamed", upload, "", False)):
            with self.subTest(name=name, inside=bool(inside)):
                source = self.folder / "KhaozEngine.Render3D/Scene3D.CascadeGeometry.cs"
                source.parent.mkdir(exist_ok=True)
                source.write_text(shape % (name, inside, after))
                self.assertEqual(open_issues(self.folder), list(WATCHED.values()) if found else [])
        self.assertEqual(open_issues(self.folder / "elsewhere"), [])

    def test_a_picture_far_from_the_committed_one_is_marked_and_fails_nothing(self):
        committed = self.folder / "checkout/KhaozEngine.Render.Tests/Gpu/goldens"
        folder = self.folder / f"{ARTIFACTS[HARDWARE]}linux/goldens"
        for path in (committed, folder / "grids", folder / "compare-1/pictures"):
            path.mkdir(parents=True)
        self.evidence(HARDWARE)
        near = [(0.5 + step / 1000, 0.5) for step in range(10)]
        for number, (managed, cpp) in enumerate((*near, (0.58, 0.5), (0.5, 0.6))):
            scene = f"scene{number}.vulkan-native"
            (committed / f"{scene}.txt").write_text("0.5 0.5 0.5\n")
            (folder / f"grids/{scene}.txt").write_text(f"0.5 0.5 {managed}\n")
            (folder / f"compare-1/pictures/{scene}.got.txt").write_text(f"0.5 0.5 {cpp}\n")
        receipt = verdict(self.folder, HARDWARE, ["linux"], self.folder / "checkout")[0]
        self.assertTrue(receipt["good"])
        rows = receipt["systems"][0]["golden_distances"]
        self.assertEqual([(row["scene"], row["look"]) for row in rows[:3]],
                         [("scene11", True), ("scene10", True), ("scene9", False)])

    def test_a_red_managed_reference_is_no_cpp_fault(self):
        self.evidence(HARDWARE, failed=["Tests.Ring"], provider="control")
        self.assertEqual(self.judge(HARDWARE)["systems"][0]["runs"][0]["failed"][0]["cause"], SHARED)

    def test_the_managed_backend_tells_a_cpp_fault_from_a_shared_one(self):
        for repeat, cause in (({"failed": [], "passed": ["Tests.Ring"]}, CPP),
                              ({"failed": [{"test": "Tests.Ring"}], "passed": []}, SHARED)):
            with self.subTest(cause=cause):
                self.evidence(HARDWARE, failed=["Tests.Ring"], repeat=repeat)
                receipt = self.judge(HARDWARE)
                self.assertFalse(receipt["good"])
                self.assertEqual(receipt["systems"][0]["runs"][0]["failed"][0]["cause"], cause)


if __name__ == "__main__":
    unittest.main()
