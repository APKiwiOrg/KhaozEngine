"""Check who may spend paid T4 minutes on the C++ Vulkan run, and that a rehearsal never passes for one."""

from dataclasses import replace
import json
from pathlib import Path
import re
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
from vulkan_hardware_host import Bundle, environment
from vulkan_hardware_plan import (GRID_URL, HARDWARE, KNOWN_RED, OTHER_MODES, REHEARSAL, STAGES, SYSTEMS,
                                  AdmissionRefusal, admit, matrix_row, stage_minutes)
from vulkan_hardware_run import Session, adapter_problems, run_tests, stage, with_references
from vulkan_hardware_verdict import ARTIFACTS, CPP, SHARED, verdict

WORKFLOWS = ROOT / ".github/workflows"
PAID = (WORKFLOWS / "gpu-hosted-bench.yml").read_text()
FREE = {name: (WORKFLOWS / f"cpp-vulkan-{name}.yml").read_text() for name in ("prepare", "rehearsal")}
FREE_RUNNERS = {"ubuntu-24.04", "windows-2022"}
DISPATCH = {**OTHER_MODES, "WORKFLOW_RUN_ATTEMPT": "1", "WORKFLOW_REF": "refs/heads/main", "TESTED_REF": "a" * 40,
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
        broken = [("RERUN", "WORKFLOW_RUN_ATTEMPT", "2"), ("WORKFLOW_REF", "WORKFLOW_REF", "refs/heads/topic"),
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

    def test_the_paid_job_waits_for_the_free_ones_and_stays_under_the_cap(self):
        job = jobs(PAID)["cpp-vulkan-hardware"]
        self.assertIn("    needs: [cpp-vulkan-admission, cpp-vulkan-prepare]\n", job)
        self.assertIn("    if: github.run_attempt == 1\n", job)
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
                self.assertNotIn("gpu-t4", workflow)
                self.assertNotIn("gpu-hosted-bench.yml@", workflow)
                runners = re.findall(r"^ +(?:runs-on|runner): (.+)$", workflow, re.M)
                named = {label for runner in runners for label in re.findall(r"[a-z]+-\d{2}[\d.]*", runner)}
                self.assertLessEqual(named, FREE_RUNNERS)
                for runner in runners:
                    self.assertRegex(runner, r"^(ubuntu-24\.04|windows-2022|\$\{\{ matrix\.runner \}\}|"
                                             r"\$\{\{ matrix\.system == 'windows' && 'windows-2022' \|\| 'ubuntu-24\.04' \}\})$")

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

    def run_with(self, *, provider="CppVulkanProvider", device="CppGpuDevice", digest=DIGEST, adapter=T4):
        def launch(command, env, log, seconds, **options):
            folder = Path(env["KE_VULKAN_SUITE_EVIDENCE"])
            (folder / "host.device.json").write_text(json.dumps(
                {"Provider": provider, "Device": device, "NativeSha256": digest}))
            (folder / "vulkan-1.jsonl").write_text(json.dumps({"kind": "device", **adapter}) + "\n")
            return 0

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

    def test_a_stage_without_time_left_is_dropped_by_name(self):
        self.session.state["deadline"] = 0
        record = run_tests(self.session, self.bundle.runs[0])
        self.assertEqual((record["ended"], record["not_run"]), ("dropped", [self.case[2]]))

    def test_a_picture_without_a_reference_is_not_compared(self):
        reference = self.root / "evidence/goldens/reference/run.json"
        reference.parent.mkdir(parents=True)
        reference.write_text(json.dumps({"unfinished": ["Tests.Golden.Late"]}))
        compare = replace(self.bundle.runs[0], stage="goldens", golden="compare", selection="Category=Golden")
        self.assertEqual(with_references(self.bundle, compare).selection,
                         "(Category=Golden)&FullyQualifiedName!=Tests.Golden.Late")

    def test_the_workflow_cannot_make_a_run_write_the_committed_goldens(self):
        with patch.dict("os.environ", {"KE_UPDATE_GOLDENS": "1", "KE_VULKAN_GOLDEN_RECORD": "1"}):
            env = environment(self.bundle, self.bundle.runs[0], HARDWARE)
        self.assertFalse({"KE_UPDATE_GOLDENS", "KE_VULKAN_GOLDEN_RECORD"} & set(env))


class VerdictTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)

    def evidence(self, kind, *, system="linux", failed=(), not_run=(), repeat=None,
                 provider="candidate"):
        folder = self.folder / f"{ARTIFACTS[kind]}{system}"
        run = {"stage": "rings", "name": "render", "kind": "tests"}
        self.write(folder / "bundle.json", {
            "system": system, "runs": [run], "selected": {"rings/render": 2}, "left_out": {},
            "source": {"commit": "a" * 40}, "qualification": {"sha256": DIGEST, "producer": {"run": 1}}})
        self.write(folder / "session.json", {"kind": kind, "stopped": None, "validation": True, "adapter": T4})
        rows = [{"test": test, "method": test, "reason": "differs"} for test in failed]
        self.write(folder / "rings/render/run.json", {
            "stage": "rings", "run": "render", "provider": provider, "ended": "finished", "selected": 2, "outcomes": {"Passed": 1},
            "failed": rows, "not_run": list(not_run)})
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

    def test_a_system_without_evidence_is_no_pass(self):
        self.evidence(HARDWARE)
        self.assertTrue(self.judge(HARDWARE)["good"])
        self.assertFalse(self.judge(HARDWARE, ("linux", "windows"))["good"])

    def test_a_dropped_test_is_no_pass(self):
        self.evidence(HARDWARE, not_run=["Tests.Ring"])
        self.assertFalse(self.judge(HARDWARE)["good"])

    def test_a_red_test_that_software_shows_too_is_no_finding_about_the_driver(self):
        system, test = next(iter(KNOWN_RED))
        self.evidence(HARDWARE, system=system, failed=[test])
        self.assertTrue(self.judge(HARDWARE, (system,))["good"])
        self.evidence(HARDWARE, system=system, failed=[test, "Tests.Ring"])
        self.assertFalse(self.judge(HARDWARE, (system,))["good"])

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
