"""Check who may spend paid T4 minutes on the C++ Vulkan run, and that a rehearsal never passes for one."""

from contextlib import nullcontext
import ctypes
from dataclasses import replace
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
from vulkan_hardware_bundle import copy_layer, gpu_facts, remaining, split, write_inventories
from vulkan_driver_reload import INSTANCES, count_reloads as probe_driver, library_stem
from vulkan_hardware_host import KEEP_DRIVER, Bundle, Ending, environment, launch
from vulkan_hardware_memory import LinuxTree
from vulkan_hardware_plan import (ADAPTERS, BY_CATEGORY, DRIVER_MISSING, FENCE, GRID_URL, HARDWARE, IDLE, LAYER_MISSING,
                                  LOST_ALONE, MEMORY, NAMED, OTHER_MODES, OWNER_TEST, REHEARSAL, ROUTES, STAGES,
                                  SUBMIT_LOSS, SYSTEMS, TRACE, TRACED, WATCHED, AdmissionRefusal, Run, admit, elsewhere,
                                  matrix_row, on_a_branch, open_issues, required, runs, step_minutes, windows)
from vulkan_hardware_run import (GRACE_SECONDS, QUERY_SECONDS, RECHECK_SECONDS, WINDOW_RESERVE, Session, adapter,
                                 adapter_problems, begin, count_reloads, ends_of, fnv1a, keep_gpu_on, open_window, recheck,
                                 run_cache, run_native, run_tests, run_window, share, stage, unrecorded, window_seconds)
from vulkan_hardware_verdict import ARTIFACTS, CPP, EXPECTED, OPEN, SHARED, table, verdict

WORKFLOWS = ROOT / ".github/workflows"
PAID = (WORKFLOWS / "gpu-hosted-bench.yml").read_text()
FREE = {name: (WORKFLOWS / f"cpp-vulkan-{name}.yml").read_text() for name in ("prepare", "rehearsal")}
FREE_RUNNERS = {"ubuntu-22.04", "ubuntu-24.04", "windows-2022"}
# The runner or the called workflow of every job in the file that the paid runner group admits.
RUNNERS = {"legs": "ubuntu-latest", "bench": "${{ matrix.runner }}",
           "renderer-tooling-validation": "./.github/workflows/tooling-validation.yml",
           "renderer-bench": "${{ matrix.runner }}", "cpp-vulkan-admission": "ubuntu-24.04",
           "cpp-vulkan-prepare": "./.github/workflows/cpp-vulkan-prepare.yml",
           "cpp-vulkan-hardware": "${{ matrix.runner }}", "cpp-vulkan-verdict": "ubuntu-24.04"}
# USD a minute. The owner's limit for two passes on both systems.
RATES, LIMIT = {"linux": 0.01753, "windows": 0.102}, 15
DISPATCH = {**OTHER_MODES, "WORKFLOW_EVENT": "workflow_dispatch", "WORKFLOW_RUN_ATTEMPT": "1",
            "WORKFLOW_REF": "refs/heads/main", "TESTED_REF": "a" * 40,
            "CPP_VULKAN_PRODUCT_RUN": "51406569792", "CPP_VULKAN_SYSTEMS": "both"}
T4 = {"name": "Tesla T4", "vendor": 0x10DE, "driver_id": 4, "driver_name": "NVIDIA", "driver_info": "596.86",
      "driver_version": 2500100096}
LLVMPIPE = {"name": "llvmpipe (LLVM 20.1.2, 256 bits)", "vendor": 0x10005, "driver_id": 13, "driver_name": "llvmpipe",
            "driver_info": "Mesa 25.2.8", "driver_version": 1}
DIGEST = "b" * 64


def seed(data, result=0):
    """What the audit library records of a cache that starts with these bytes."""
    return {"kind": "pipeline_cache", "seed": len(data), "hash": fnv1a(data), "result": result}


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
                self.assertEqual(admit({**DISPATCH, "CPP_VULKAN_SYSTEMS": choice}, lambda commit: True), systems)

    def test_every_other_dispatch_is_refused_before_a_paid_runner(self):
        broken = [("RERUN", "WORKFLOW_RUN_ATTEMPT", "2"), ("EVENT", "WORKFLOW_EVENT", "push"),
                  ("WORKFLOW_REF", "WORKFLOW_REF", "refs/heads/topic"),
                  ("COMMIT", "TESTED_REF", "main"), ("NO_BRANCH", "TESTED_REF", "b" * 40),
                  ("PRODUCT_RUN", "CPP_VULKAN_PRODUCT_RUN", ""), ("SYSTEMS", "CPP_VULKAN_SYSTEMS", "none")]
        broken += [("MIXED_MODES", name, "other") for name in OTHER_MODES]
        for reason, name, value in broken:
            with self.subTest(name=name, reason=reason), self.assertRaises(AdmissionRefusal) as refusal:
                admit({**DISPATCH, name: value}, lambda commit: commit == DISPATCH["TESTED_REF"])
            self.assertEqual(refusal.exception.reason, reason)

    def test_a_commit_that_is_on_no_branch_is_a_strangers(self):
        with tempfile.TemporaryDirectory() as folder:
            def git(*command, where="origin"):
                return subprocess.run(["git", "-C", f"{folder}/{where}", "-c", "user.name=t", "-c", "user.email=t@example.invalid",
                                       *command], check=True, capture_output=True, text=True).stdout.strip()

            os.mkdir(f"{folder}/origin")
            git("init", "-q", "-b", "main")
            git("commit", "-q", "--no-verify", "--allow-empty", "-m", "base")
            git("branch", "topic")
            base = git("rev-parse", "HEAD")
            subprocess.run(["git", "clone", "-q", f"{folder}/origin", f"{folder}/clone"], check=True, capture_output=True)
            # The object is there, as after a checkout of a fork's commit, and no branch leads to it.
            stranger = git("commit-tree", f"{base}^{{tree}}", "-p", base, "-m", "fork", where="clone")
            self.assertTrue(on_a_branch(base, f"{folder}/clone"))
            self.assertFalse(on_a_branch(stranger, f"{folder}/clone"))
            self.assertFalse(on_a_branch("b" * 40, f"{folder}/clone"))

    def test_the_admission_sees_every_branch(self):
        self.assertIn("          fetch-depth: 0\n", jobs(PAID)["cpp-vulkan-admission"])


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

    def test_every_job_of_the_paid_file_keeps_its_runner(self):
        found = {name: re.findall(r"(?m)^    (?:runs-on|uses):(.*)$", body) for name, body in jobs(PAID).items()}
        self.assertEqual(found, {name: [f" {runner}"] for name, runner in RUNNERS.items()})
        self.assertEqual([name for name, body in jobs(PAID).items() if "cpp-vulkan-admission.outputs.matrix" in body],
                         ["cpp-vulkan-hardware"])

    def test_no_other_workflow_names_a_paid_runner(self):
        for path in WORKFLOWS.glob("*.y*ml"):
            with self.subTest(workflow=path.name):
                self.assertNotRegex(path.read_text(encoding="utf-8"),
                                    "machine/" if path.name == "gpu-hosted-bench.yml" else "machine/|gpu-t4|gpu-bench")
        self.assertEqual(matrix_row("linux", "77", "1")["runner"],
                         "machine/gpu=t4/cpu=4/tenancy=on_demand/regions=us-east-1/id=77-1-cpp-vulkan-linux")
        self.assertEqual(matrix_row("windows", "77", "1")["runner"], "gpu-t4-windows")

    def test_the_paid_job_waits_for_the_free_ones_and_limits_every_step(self):
        job = jobs(PAID)["cpp-vulkan-hardware"]
        self.assertIn("    needs: [cpp-vulkan-admission, cpp-vulkan-prepare]\n", job)
        for step in steps(job):
            self.assertRegex(step, r"(?m)^        timeout-minutes: \d+$")
        self.assertNotRegex(job, r"dotnet (build|restore|test)|setup-dotnet|actions/checkout")

    def test_the_clock_starts_with_the_job_and_leaves_room_for_the_repeat_and_the_upload(self):
        job = jobs(PAID)["cpp-vulkan-hardware"]
        self.assertIn("    timeout-minutes: ${{ matrix.cap }}\n", job)
        self.assertEqual([step.count("JOB_BEGAN=") for step in steps(job)[:3]], [1, 1, 0])
        self.assertIn("begin hardware --minutes ${{ matrix.clock }} --since ${{ env.JOB_BEGAN }}\n", job)
        upload = int(re.search(r"timeout-minutes: (\d+)", steps(job)[-1])[1])
        for name in SYSTEMS:
            with self.subTest(system=name):
                row = matrix_row(name)
                self.assertLess(row["clock"] + RECHECK_SECONDS / 60 + upload, row["cap"])

    def test_two_passes_on_both_systems_stay_under_the_cost_limit(self):
        # GitHub gives a cancelled job 5 more minutes, and machine.dev ends an idle machine after 10.
        minutes = {"linux": matrix_row("linux")["cap"] + 5 + 10, "windows": matrix_row("windows")["cap"] + 5}
        self.assertLess(2 * sum(RATES[name] * minutes[name] for name in SYSTEMS), LIMIT)

    def test_each_stage_has_its_own_step_with_room_for_its_runs(self):
        found = []
        for step in steps(jobs(PAID)["cpp-vulkan-hardware"]):
            name = re.search(r"^        run: \$\{\{ matrix\.tool \}\} (\w+)$", step, re.M)
            if name:
                found.append(name[1])
                # A run that ends late takes the time from the next one, so only the last one can pass the sum.
                self.assertGreater(int(re.search(r"timeout-minutes: (\d+)", step)[1]),
                                   step_minutes(name[1]) + GRACE_SECONDS / 60)
                self.assertEqual("steps.adapter.outcome == 'success'" in step, name[1] != "adapter")
        self.assertEqual(tuple(found), STAGES)
        self.assertLessEqual({run.started_by for run in runs("")}, set(STAGES))

    def test_what_a_pass_has_to_finish_comes_first_with_its_time_measured_without_any_saving(self):
        # Minutes on the first paid Tesla T4, where every device started the GPU anew. The memory runs and two of
        # the losses are not measured.
        needed = {"rings/contracts": 7.1, "window/smoke": 0.5, "cache/pipelines": 1, "rings/render-fixture": 0.4,
                  "passes/memory": 1, "passes/memory-managed": 1, "compute/render": 2.3, "rings/render": 3.8,
                  "rings/native": 5.1, "rings/fixture": 5.1, "rings/loss": 1.6}
        planned = {f"{run.stage}/{run.group or run.name}": run.minutes for run in
                   sorted(runs(""), key=lambda run: STAGES.index(run.started_by)) if run.stage != "adapter"}
        self.assertEqual(list(planned)[:len(needed)], list(needed))
        self.assertEqual({re.sub("/loss-.*", "/loss", name) for name in required("linux")}, set(needed))
        self.assertEqual(set(required("linux")) - set(required("windows")),
                         {name for name in required("linux") if "fixture" in name or "loss" in name})
        for name, minutes in needed.items():
            self.assertGreaterEqual(planned[name], minutes * 1.1, name)
        self.assertLess(sum(needed.values()), SYSTEMS["linux"].clock * 0.6)

    def test_windows_leaves_named_runs_to_linux_and_nothing_else(self):
        self.assertEqual([f"{run.stage}/{run.name}" for run in elsewhere("windows")], ["passes/others", "temporal/core"])
        self.assertEqual(elsewhere("linux"), [])
        self.assertFalse({"passes/others", "temporal/core"} & {*required("linux"), *required("windows")})
        for system in SYSTEMS:
            # A step without a run ends red.
            self.assertEqual({run.started_by for run in runs("") if system in run.systems}, set(STAGES))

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
            self.assertEqual(ours.replace("begin hardware", "begin"), theirs.replace("begin rehearsal", "begin"))

    def test_the_rehearsal_leaves_no_second_validation_layer_on_the_path(self):
        setup = [step for step in steps(jobs(FREE["rehearsal"])["rehearsal"]) if "setup-windows.ps1" in step]
        self.assertEqual(len(setup), 1)
        self.assertRegex(setup[0], r"(?s)setup-windows\.ps1.*\n          Clear-Content \$env:GITHUB_PATH\n")

    def test_only_the_free_window_job_may_expect_present_fences_of_every_loader(self):
        self.assertNotIn("--fences", PAID)
        self.assertEqual([name for name, body in jobs(FREE["rehearsal"]).items() if "--fences" in body], ["window"])

    def test_the_short_job_runs_the_steps_that_hold_what_a_pass_has_to_show_first(self):
        steps_run = re.search(r"^ +for step in ([\w ]+); do$", jobs(FREE["rehearsal"])["window"], re.M)[1].split()
        self.assertEqual(steps_run, list(STAGES[1:1 + len(steps_run)]))
        self.assertIn('"$tool" passes --only loss || red=1\n', jobs(FREE["rehearsal"])["window"])
        self.assertNotIn("--only", PAID)
        held = {run.kind for run in runs("") if run.started_by in steps_run}
        self.assertLessEqual({"window", "cache"}, held)
        self.assertEqual({run.provider for run in runs("") if run.started_by in steps_run and MEMORY in run.selection
                          and run.stage == "passes"}, {"candidate", "control"})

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
        self.session.state = {"kind": HARDWARE, "deadline": 1e12, "stopped": None, "adapter": None, "validation": True,
                              "routes": ROUTES[HARDWARE, "linux"]}
        self.session.save()

    def results(self, outcome):
        method, _, name = self.case[1].rpartition(".")
        return f"""<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
            <Results>{"".join(f"""<UnitTestResult testId="{self.case[3]}" testName="{self.case[2]}" outcome="{part}"
                executionId="{number}"><Output><ErrorInfo><Message>needs a flag</Message></ErrorInfo></Output>
                </UnitTestResult>""" for number, part in enumerate(outcome.split("+")))}</Results>
            <TestDefinitions><UnitTest id="{self.case[3]}">
                <TestMethod codeBase="{self.case[0]}.dll" className="{method}" name="{name}" /></UnitTest></TestDefinitions>
            </TestRun>"""

    def run_with(self, *, provider="CppVulkanProvider", device="CppGpuDevice", digest=DIGEST, adapter=T4,
                 outcome="Passed", log="", ending=Ending("finished", 0, 900, 9000), traces=((),), seconds=None, act=None):
        output = log

        def launch(command, env, log, seconds, **options):
            log.write_text(output)
            if ending.how == "killed":
                return ending
            if outcome:
                (log.parent / "results.trx").write_text(self.results(outcome))
            folder = Path(env["KE_VULKAN_SUITE_EVIDENCE"])
            (folder / "host.device.json").write_text(json.dumps(
                {"Provider": provider, "Device": device, "NativeSha256": digest}))
            for process, trace in enumerate(traces):
                (folder / f"vulkan-{process}.jsonl").write_text(
                    "".join(json.dumps(row) + "\n" for row in ({"kind": "device", **adapter}, *trace)))
            return ending

        with patch("vulkan_hardware_run.launch", launch):
            return act() if act else run_tests(self.session, self.bundle.runs[0], seconds)

    def test_a_run_on_the_right_provider_library_and_driver_goes_on(self):
        record = self.run_with()
        self.assertEqual((record["ended"], record["problems"], record["unproven"]), ("finished", [], 0))
        self.assertIsNone(self.session.state["stopped"])

    def test_a_stage_that_skipped_a_test_or_lost_its_process_is_no_success(self):
        for name, evidence, code in (("passed", {}, 0), ("skipped", {"outcome": "Passed+NotExecuted"}, 1),
                                     ("crashed", {"ending": Ending("finished", 134, 900, 9000)}, 1),
                                     ("nothing ran", {"outcome": None}, 1)):
            with self.subTest(name=name):
                self.setUp()
                if name == "nothing ran":
                    self.bundle.inventory(self.bundle.runs[0]).unlink()
                self.assertEqual(self.run_with(**evidence, act=lambda: stage(self.bundle, "rings")), code)

    def test_a_step_that_has_nothing_to_run_is_no_success(self):
        self.assertEqual(stage(self.bundle, "rings", "typo"), 2)
        self.assertEqual(stage(self.bundle, "temporal"), 2)

    def test_a_short_rehearsal_can_start_one_group_of_a_step(self):
        run = self.bundle.runs[0]
        self.bundle.runs = [replace(run, name="fixture"), replace(run, name="loss-1", group="loss"), run]
        for only, names in (("loss", ["loss-1"]), ("", ["fixture", "loss-1", "render"])):
            started = []

            def start(session, run, seconds):
                started.append(run.name)
                return {"ended": "finished", "outcomes": {"Passed": 1}}

            with self.subTest(only=only), patch("vulkan_hardware_run.run_tests", start):
                self.assertEqual(stage(self.bundle, "rings", only), 0)
                self.assertEqual(started, names)

    def test_a_skipped_test_is_recorded_with_its_reason(self):
        self.assertEqual(self.run_with(outcome="NotExecuted")["skipped"],
                         [{"test": self.case[2], "reason": "needs a flag"}])

    def test_a_substituted_provider_library_or_driver_stops_every_later_stage(self):
        for problem, evidence in (("PROVIDER_SUBSTITUTION", {"provider": "VulkanBackendProvider", "device": "VulkanGpuDevice"}),
                                  ("NATIVE_LIBRARY_SUBSTITUTION", {"digest": "c" * 64}),
                                  ("ADAPTER_MISMATCH", {"adapter": LLVMPIPE})):
            with self.subTest(problem=problem):
                self.setUp()
                self.assertEqual(self.run_with(**evidence)["problems"], [problem])
                self.assertEqual(stage(self.bundle, "rings"), 2)

    def test_a_driver_that_is_gone_after_it_had_opened_stops_every_later_stage(self):
        opened, gone, other = ({"kind": "instance"}, *({"kind": "instance_refused", "result": code} for code in (-9, -7)))
        for name, traces, problems in (("gone", ((opened, opened, gone),), ["DRIVER_LOST"]),
                                       ("gone in the second process", ((opened,), (opened, gone)), ["DRIVER_LOST"]),
                                       ("never there for the first process", ((gone,), (opened, opened)), []),
                                       ("never there for the second process", ((opened, opened), (gone,)), []),
                                       ("there after a refusal", ((gone, opened, opened),), []),
                                       ("refused for another reason", ((opened, opened, other),), [])):
            with self.subTest(name=name):
                self.setUp()
                record = self.run_with(traces=traces)
                self.assertEqual(record["problems"], problems)
                self.assertEqual(record["most_instances"], max(trace.count(opened) for trace in traces))
                if problems:
                    self.assertEqual(stage(self.bundle, "rings"), 2)
                else:
                    self.assertIsNone(self.session.state["stopped"])

    def test_only_long_test_processes_on_linux_keep_the_driver_loaded(self):
        run = self.bundle.runs[0]
        for system, kind, loader, kept in (("linux", "tests", "audit", "1"), ("linux", "tests", "fixture", "1"),
                                           ("linux", "recheck", "audit", "1"), ("linux", "native", "fixture", None),
                                           ("linux", "window", "audit", None), ("windows", "tests", "audit", None)):
            with self.subTest(system=system, kind=kind, loader=loader), \
                    patch.dict("os.environ", {"SystemRoot": "C:/Windows", KEEP_DRIVER: "x"}):
                self.bundle.windows = system == "windows"
                env = environment(self.bundle, replace(run, kind=kind, loader=loader), HARDWARE)
                self.assertEqual(env.get(KEEP_DRIVER), kept)

    def test_only_the_sample_starts_with_the_pipelines_of_earlier_processes(self):
        planned = [run for run in runs("") if run.kind == "tests" and run.stage != "adapter"]
        folders = {}
        for run in planned:
            with self.subTest(run=run.name), patch.dict("os.environ", {"KE_VULKAN_PIPELINE_CACHE": "/home/user"}):
                folder = environment(self.bundle, run, HARDWARE).get("KE_VULKAN_PIPELINE_CACHE")
                self.assertEqual(folder is None, run.required)
                folders.setdefault(run.provider, set()).add(folder)
        kept = [folder for found in folders.values() for folder in found - {None}]
        self.assertEqual((len(kept), len(set(kept))), (2, 2))
        self.assertFalse([folder for folder in kept if self.bundle.evidence in Path(folder).parents])
        for run in runs(""):
            if run.kind != "tests" or run.stage == "adapter":
                self.assertNotIn("KE_VULKAN_PIPELINE_CACHE", environment(self.bundle, run, HARDWARE))

    def test_the_repeat_of_a_red_test_starts_like_the_run_that_was_red(self):
        rings, repeated = self.bundle.runs[0], []
        self.bundle.runs = [rings, replace(rings, stage="passes", name="scene", cached=True)]
        for run in self.bundle.runs:
            folder = self.root / "evidence" / run.stage / run.name
            folder.mkdir(parents=True)
            (folder / "run.json").write_text(json.dumps({"failed": [{"method": "Tests.Ring"}]}))
        with patch("vulkan_hardware_run.run_tests", lambda session, run, limit: repeated.append((run.name, run.cached))):
            recheck(self.session, replace(rings, stage="recheck", name="managed", provider="control"))
        self.assertEqual(repeated, [("rings-render", False), ("passes-scene", True)])

    def test_a_run_records_the_cache_its_first_and_last_device_started_with(self):
        def cache(seed, result=0):
            return {"kind": "pipeline_cache", "seed": seed, "result": result}

        for traces, seen in ((((cache(0), cache(900), cache(5000)),), {"first": 0, "last": 5000}),
                             (((cache(700, -3), cache(0), cache(32)), (cache(9),)), {"first": 0, "last": 32}),
                             (((),), None)):
            with self.subTest(seen=seen):
                self.setUp()
                self.assertEqual(self.run_with(traces=traces)["cache_bytes"], seen)

    def test_a_probe_counts_how_often_the_driver_comes_and_goes(self):
        class Loader:
            def __init__(self, keeps, room=INSTANCES):
                self.keeps, self.room, self.loaded = keeps, room, False

            def vkCreateInstance(self, info, allocator, instance):
                if not self.loaded and not self.room:
                    return -9
                self.room -= not self.loaded
                self.loaded = True
                return 0

            def vkDestroyInstance(self, instance, allocator):
                self.loaded = self.keeps

        driver, layer, always = "libGLX_nvidia.so.580.126.20", "libVkLayer.so", {"libc.so.6"}
        for loader, name, seen in (
                (Loader(True, 1), driver, (INSTANCES, 1, 0, None, {})),
                (Loader(False), driver, (INSTANCES, INSTANCES, INSTANCES, None, {driver: INSTANCES})),
                (Loader(False), layer, (INSTANCES, 0, 0, None, {layer: INSTANCES})),
                (Loader(False, 27), driver, (27, 27, 27, -9, {driver: 27}))):
            with self.subTest(seen=seen):
                counted = probe_driver(loader, "libGLX_nvidia.so", lambda: always | ({name} if loader.loaded else set()))
                self.assertEqual(tuple(counted.values()), seen)
        for name in ("libGLX_nvidia.so.0", "/usr/lib/x86_64-linux-gnu/libGLX_nvidia.so.0"):
            manifest = self.root / "icd.json"
            manifest.write_text(json.dumps({"ICD": {"library_path": name}}))
            self.assertEqual(library_stem(manifest), "libGLX_nvidia.so")

    def test_a_driver_that_does_not_stay_loaded_ends_the_run_in_the_adapter_stage(self):
        good = {"opened": 40, "loads": 1, "unloads": 0, "refused": None, "unloaded": {}}
        run, seen = replace(self.bundle.runs[0], stage="adapter"), []
        for kept, stopped in ((good, False), ({**good, "unloads": 1}, True), ({**good, "loads": 2}, True),
                              ({**good, "opened": 27, "refused": -9}, True), ({**good, "unloaded": {"libX11.so.6": 40}}, False),
                              (None, True)):
            def probe(command, env, **options):
                seen.append(env.get(KEEP_DRIVER))
                return subprocess.CompletedProcess(command, 0, json.dumps(kept if env.get(KEEP_DRIVER) else good) if kept else "")

            with self.subTest(kept=kept), patch.dict("os.environ", {"VK_DRIVER_FILES": "icd.json"}), \
                    patch("vulkan_hardware_run.subprocess.run", probe):
                self.setUp()
                self.run_with(act=lambda: adapter(self.session, run))
                self.assertEqual("DRIVER_NOT_KEPT" in (self.session.state["stopped"] or ""), stopped)
                self.assertEqual(seen, ["1", None])
                seen.clear()

    def test_a_windows_machine_without_its_graphics_driver_is_given_back_before_a_device_opens(self):
        run = replace(self.bundle.runs[0], stage="adapter")
        gone, broken = FileNotFoundError("nvidia-smi"), "NVIDIA-SMI has failed"
        for name, windows_machine, kind, answer, opens, tried, stopped in (
                ("not installed", True, HARDWARE, "TCC", False, 0, True), ("installed", True, HARDWARE, "WDDM", True, 1, False),
                ("no answer, but a device", True, HARDWARE, gone, True, 1, False),
                ("no answer and no device", True, HARDWARE, gone, False, 2, True),
                ("an error and no device", True, HARDWARE, broken, False, 2, True),
                ("another fault", True, HARDWARE, "WDDM", False, 2, False),
                ("a rehearsal", True, REHEARSAL, "TCC", True, 1, False), ("linux", False, HARDWARE, "TCC", True, 1, False)):
            with self.subTest(name=name):
                self.setUp()
                self.bundle.windows, self.session.state["kind"] = windows_machine, kind
                calls, opened = [], []

                def ask(command, **options):
                    calls.append(command[0])
                    if isinstance(answer, Exception):
                        raise answer
                    ended = subprocess.CompletedProcess(command, 9 if answer == broken else 0, f"{answer}\n")
                    if options["check"]:
                        ended.check_returncode()
                    return ended

                def open_device(session, run):
                    opened.append(run)
                    return {"outcomes": {"Passed": int(opens)}}

                with patch("vulkan_hardware_run.subprocess.run", ask), \
                        patch("vulkan_hardware_run.run_tests", open_device), \
                        patch("vulkan_hardware_run.count_reloads", lambda session, run: {}), \
                        patch("vulkan_hardware_run.reload_problem", lambda seen: None):
                    adapter(self.session, run)
                self.assertEqual(calls, ["nvidia-smi"] * (windows_machine and kind == HARDWARE))
                self.assertEqual(len(opened), tried)
                self.assertEqual((self.session.state["stopped"] or "").startswith(DRIVER_MISSING), stopped)
                self.assertEqual(bool(self.session.state["stopped"]), not opens)

    def test_a_machine_whose_validation_layer_does_not_load_is_given_back_after_the_first_test(self):
        run = replace(self.bundle.runs[0], stage="adapter", name="report", validation="strict")
        for kind in (HARDWARE, REHEARSAL):
            for windows_machine in (True, False):
                for layer in (True, False):
                    with self.subTest(kind=kind, windows=windows_machine, layer=layer):
                        self.setUp()
                        self.bundle.windows, self.session.state["kind"] = windows_machine, kind
                        opened, probed = [], []

                        def open_device(session, run):
                            opened.append(run.validation)
                            return {"outcomes": {"Passed": 1} if layer or not run.validation else {}}

                        with patch("vulkan_hardware_run.driver_model", lambda: "WDDM"), \
                                patch("vulkan_hardware_run.run_tests", open_device), \
                                patch("vulkan_hardware_run.count_reloads", lambda session, run: probed.append(run)), \
                                patch("vulkan_hardware_run.reload_problem", lambda seen: None):
                            adapter(self.session, run)
                        self.assertEqual(opened, ["strict"] if layer else ["strict", ""])
                        self.assertEqual((self.session.state["stopped"] or "").partition(",")[0], "" if layer else LAYER_MISSING)
                        self.assertEqual(len(probed), layer and not windows_machine)

    def test_a_rehearsal_probes_a_driver_that_can_leave_beside_lavapipe(self):
        drivers = [self.root / name for name in ("lvp_icd.x86_64.json", "virtio_icd.x86_64.json")]
        for path in drivers:
            path.touch()
        (self.root / "evidence/adapter").mkdir()
        for kind, expected in ((REHEARSAL, drivers), (HARDWARE, drivers[:1])):
            seen = []

            def probe(command, env, **options):
                seen.append((env["VK_DRIVER_FILES"], command[-1]))
                return subprocess.CompletedProcess(command, 0, "{}")

            self.session.state["kind"] = kind
            with self.subTest(kind=kind), patch.dict("os.environ", {"VK_DRIVER_FILES": str(drivers[0])}), \
                    patch("vulkan_hardware_run.subprocess.run", probe):
                count_reloads(self.session, replace(self.bundle.runs[0], stage="adapter"))
                self.assertEqual(seen, [(os.pathsep.join(map(str, expected)), str(drivers[0]))] * 2)

    def test_the_memory_figures_come_from_a_process_of_their_own_on_both_backends(self):
        planned = runs("")
        self.assertEqual([(run.provider, run.stage) for run in planned if run.selection.startswith(f"(FullyQualifiedName~{MEMORY})")],
                         [("candidate", "passes"), ("control", "passes")])
        self.assertIn(f"FullyQualifiedName!~{MEMORY}", next(run.selection for run in planned if run.stage == "temporal"))

    def test_a_case_that_can_crash_runs_alone_and_leaves_its_stack(self):
        planned = runs("")
        losses = {run.name: run for run in planned if run.group == "loss"}
        fixture = next(run for run in planned if run.name == "fixture")
        self.assertEqual({name for name, run in losses.items() if not run.unloads}, {"loss-faulted-count-kept"})
        self.assertEqual(losses["loss-faulted-count"].selection, losses["loss-faulted-count-kept"].selection)
        self.assertEqual(len({run.selection for run in losses.values()}), 8)
        for backend in ("cpp", "managed"):
            self.assertIn(f'~.{LOST_ALONE}&DisplayName~backend: "{backend}"', losses[f"loss-alone-{backend}"].selection)
        self.assertLess(planned.index(fixture), min(map(planned.index, losses.values())))
        for name in (OWNER_TEST, SUBMIT_LOSS, LOST_ALONE):
            self.assertIn(f"FullyQualifiedName!~.{name}", fixture.selection)
            self.assertTrue(any(f"FullyQualifiedName~.{name}" in run.selection for run in losses.values()))
        for run, kept, dumped in ((fixture, "1", False), (losses["loss-submit"], None, True),
                                  (losses["loss-alone-cpp"], None, True), (losses["loss-alone-managed"], None, True),
                                  (losses["loss-faulted-count-kept"], "1", True)):
            with self.subTest(run=run.name):
                self.assertEqual(environment(self.bundle, run, HARDWARE, self.root).get(KEEP_DRIVER), kept)
                self.assertEqual(run.dumps, dumped)

    def test_a_crash_counts_even_after_the_last_result_and_the_time_of_its_stack_does_not(self):
        crash = {"signal": "SIGSEGV", "process": 77, "place": "vkDestroyInstance"}
        # What the console says, its exit code, the crashes, the time for a stack and how the run ended.
        cases = [("Passed: 1", 0, [], 60, "finished"), ("Test Run Aborted.", 1, [], 60, "crashed"),
                 ("Test Run Aborted.", 1, [crash], 60, "crashed"), ("Test Run Aborted.", 1, [crash], 15, "crashed"),
                 ("Passed: 1", 0, [crash], 15, "crashed")]
        for number, (log, code, crashes, stack, ended) in enumerate(cases):
            def capture(command, env, folder, seconds, stack_seconds, **options):
                self.assertEqual((seconds, stack_seconds), (60 + GRACE_SECONDS, stack))
                (folder / "run.log").write_text(log)
                (folder / "results.trx").write_text(self.results("Passed"))
                time.sleep(0.2)
                return {"ending": Ending("finished", code, 900, 9000), "seconds": 0.1, "driver_kept": False,
                        "crashes": crashes}

            run = replace(self.bundle.runs[0], name=f"loss-{number}", loader="fixture", dumps=True)
            shutil.copyfile(self.bundle.inventory(self.bundle.runs[0]), self.bundle.inventory(run))
            with self.subTest(log=log, crashes=crashes, stack=stack), patch("vulkan_hardware_run.capture", capture):
                record = run_tests(self.session, run, 60)
                self.assertEqual((record["ended"], record["seconds"]), (ended, 0.1))
                self.assertEqual(record["stacks"], {"driver_kept": False, "crashes": crashes})

    def test_the_processes_of_a_group_count_once_in_their_step(self):
        self.assertEqual(sum(run.minutes for run in runs("") if run.group == "loss"), 9 * 3)
        named = {(run.stage, run.group or run.name): run.minutes for run in runs("") if run.started_by == "passes"}
        self.assertEqual(step_minutes("passes"), sum(named.values()))

    def test_a_gpu_that_cannot_be_kept_on_costs_time_and_ends_nothing(self):
        for answer, kept in (([sys.executable, "-c", ""], True), ([sys.executable, "-c", "raise SystemExit(1)"], False),
                             (["/nowhere/sudo"], False)):
            def run(command, start=subprocess.run, answer=answer, **options):
                self.assertEqual(command, ["sudo", "-n", "nvidia-smi", "-pm", "1"])
                return start(answer, **options)

            with self.subTest(answer=answer), patch("vulkan_hardware_run.subprocess.run", run):
                self.assertEqual(keep_gpu_on(), kept)

    def test_a_killed_process_is_no_failed_test_and_the_next_stage_starts(self):
        record = self.run_with(ending=Ending("killed", -9, 13000, 1200))
        self.assertEqual((record["ended"], record["failed"], record["not_run"]), ("killed", [], [self.case[2]]))
        self.assertIsNone(self.session.state["stopped"])

    def test_a_process_that_breaks_off_is_named_a_crash_even_after_its_last_test(self):
        aborted = "The active test run was aborted.\nTest Run Aborted.\n"
        for name, evidence, ended in (
                ("before the last test", {"outcome": None, "ending": Ending("finished", 1, 900, 9000)}, "crashed"),
                ("teardown", {"ending": Ending("finished", 1, 900, 9000)}, "crashed"),
                ("teardown signal", {"ending": Ending("finished", 134, 900, 9000)}, "crashed"),
                ("a red test", {"outcome": "Failed", "ending": Ending("finished", 1, 900, 9000)}, "finished"),
                ("the time limit after the last test",
                 {"log": aborted, "ending": Ending("finished", 1, 900, 9000), "seconds": 20}, "limit"),
                ("teardown after a red test",
                 {"outcome": "Failed", "log": aborted, "ending": Ending("finished", 1, 900, 9000)}, "crashed")):
            with self.subTest(name=name):
                self.setUp()
                late = iter((0, 21))
                with patch("vulkan_hardware_run.time.monotonic", lambda: next(late) if "seconds" in evidence else 0):
                    self.assertEqual(self.run_with(**evidence)["ended"], ended)

    def test_a_native_case_reports_its_adapter_unless_it_brings_its_own_loader(self):
        fixture = {"KHAOZ_NATIVE_VULKAN_LOADER": "./libkhaoz_gpu_wait_fixture.so"}
        self.bundle.facts["native_cases"] = [{"name": name, "command": ["./tests"], "env": env} for name, env in
                                             (("gpu.Device.Opens", {}), ("gpu.Wait.Held", fixture), ("gpu.Wait.Parked", {}))]

        def launch(command, env, log, seconds, **options):
            if "KE_VULKAN_SUITE_EVIDENCE" in env:
                self.assertEqual(env["KHAOZ_NATIVE_VULKAN_LOADER"], str(self.bundle.audit))
                Path(env["KE_VULKAN_SUITE_EVIDENCE"], f"vulkan-{log.stem}.jsonl").write_text(
                    json.dumps({"kind": "device", **adapter}) + "\n")
            return Ending("finished", 0, 1, 9000)

        native = replace(self.bundle.runs[0], name="native", kind="native")
        for adapter, stopped in ((T4, False), (LLVMPIPE, True)):
            with self.subTest(adapter=adapter["name"]), patch("vulkan_hardware_run.launch", launch):
                record = run_native(self.session, replace(native, name=f"native-{stopped}"), 180)
                self.assertEqual((record["outcomes"], record["unproven"]), ({"Passed": 3}, 2))
                self.assertEqual([seen["name"] for seen in record["adapters"]], [adapter["name"]])
                self.assertEqual(bool(self.session.state["stopped"]), stopped)

    def test_a_native_case_that_the_end_of_its_group_cuts_off_did_not_run(self):
        self.bundle.facts["native_cases"] = [{"name": f"gpu.Wait.{name}", "command": ["./tests"], "env": {}}
                                             for name in ("Hangs", "Cut", "Late")]
        clock, limits = [0], []

        def launch(command, env, log, seconds, **options):
            limits.append(seconds)
            clock[0] += seconds
            return Ending("hung", -9, 1, 9000)

        native = replace(self.bundle.runs[0], name="native", kind="native")
        with patch("vulkan_hardware_run.launch", launch), patch("vulkan_hardware_run.time.monotonic", lambda: clock[0]):
            record = run_native(self.session, native, 80)
        self.assertEqual(limits, [60, 20])
        self.assertEqual([row["test"] for row in record["failed"]], ["gpu.Wait.Hangs"])
        self.assertEqual(record["not_run"], ["gpu.Wait.Cut", "gpu.Wait.Late"])
        self.assertEqual([case["seconds"] for case in record["cases"]], [60, 20, 0])
        clock[0] = 0
        with patch("vulkan_hardware_run.launch", launch), patch("vulkan_hardware_run.time.monotonic", lambda: clock[0]):
            self.assertEqual(len(run_native(self.session, replace(native, name="short"), 74)["not_run"]), 2)
        self.assertEqual(limits[2:], [60])

    def cache_run(self, starts, kind=HARDWARE, endings=()):
        """Two starts whose test process saves these bytes, reports these seeds and ends like this."""
        pending, ends = iter(starts), iter(endings)

        def run(session, part, seconds, extra):
            data, seeds, outcomes = next(pending)
            files = Path(extra["KE_VULKAN_PIPELINE_CACHE"])
            if data is not None:
                (files / "device.vkpipelinecache").write_bytes(data)
            folder = self.root / "evidence" / part.stage / part.name / "observations"
            folder.mkdir(parents=True)
            (folder / "vulkan-1.jsonl").write_text("".join(json.dumps(row) + "\n" for row in seeds))
            (folder.parent / "results.trx").write_text(self.results("Passed").replace('testName=', 'duration="00:01:02.5" testName='))
            return {"ended": next(ends, "finished") if outcomes else "dropped", "outcomes": outcomes}

        self.setUp()
        self.session.state["kind"] = kind
        with patch("vulkan_hardware_run.run_tests", run):
            return run_cache(self.session, replace(self.bundle.runs[0], stage="cache", name="pipelines", kind="cache"), 120)

    def test_a_second_start_has_to_take_the_cache_that_the_first_one_saved(self):
        def saved(vendor=ADAPTERS[HARDWARE].vendor, size=500, header=32):
            return struct.pack("<4I", header, 1, vendor, 7864).ljust(size, b"x")

        def takes(data):
            return saved(size=600), [seed(data), seed(saved(size=600))], green

        green, other = {"Passed": 1}, saved()[:-1] + b"y"
        cold, taken = (saved(), [seed(b"")], green), takes(saved())
        foreign, headless, empty = saved(vendor=0x10005), saved(header=31), saved(size=32)
        nameless = {key: value for key, value in seed(saved()).items() if key != "hash"}
        for name, starts, ended, red in (
                ("taken", (cold, taken), "passed", []),
                ("no file", ((None, [], green), (None, [seed(b"")], green)), "failed", ["cold", "warm"]),
                ("another vendor", ((foreign, [], green), takes(foreign)), "failed", ["cold"]),
                ("no Vulkan header", ((headless, [], green), takes(headless)), "failed", ["cold"]),
                ("only a header", ((empty, [], green), (saved(), [seed(empty)], green)), "failed", ["cold"]),
                ("no seed at all", (cold, (saved(), [], green)), "failed", ["warm"]),
                ("not offered", (cold, (saved(), [seed(b"")], green)), "failed", ["warm"]),
                ("other bytes of the same size", (cold, (saved(), [seed(other)], green)), "failed", ["warm"]),
                ("no hash", (cold, (saved(), [nameless], green)), "failed", ["warm"]),
                ("refused", (cold, (saved(), [seed(saved(), -3), seed(b"")], green)), "failed", ["warm"]),
                ("red test", ((saved(), [], {"Failed": 1}), taken), "failed", ["cold"]),
                ("no time for the second", (cold, (None, [], {})), "limit", [])):
            with self.subTest(name=name):
                record = self.cache_run(starts)
                self.assertEqual((record["ended"], [row["test"] for row in record["failed"]]), (ended, red))
                self.assertEqual(record["not_run"], ["warm"] if ended == "limit" else [])
        self.assertEqual((record["starts"][0]["bytes"], record["starts"][0]["vendor"], record["starts"][0]["seconds"]),
                         (500, 0x10DE, 62.5))
        # NVIDIA's cache fails in a rehearsal by its vendor, so the weaker rule for software never judges a T4.
        nvidia = saved(size=32)
        self.assertEqual(self.cache_run(((nvidia, [], green), (nvidia, [seed(nvidia)], green)), REHEARSAL)["ended"], "failed")
        header = saved(vendor=ADAPTERS[REHEARSAL].vendor, size=32)
        for seeds, ended in (([seed(header)], "passed"), ([seed(b"")], "failed")):
            with self.subTest(seeds=seeds):
                self.assertEqual(self.cache_run(((header, [], green), (header, seeds, green)), REHEARSAL)["ended"], ended)

    def test_the_audit_library_records_the_hash_of_the_bytes_a_cache_starts_with(self):
        class CreateInfo(ctypes.Structure):
            _fields_ = [("kind", ctypes.c_uint32), ("next", ctypes.c_void_p), ("flags", ctypes.c_uint32),
                        ("size", ctypes.c_size_t), ("data", ctypes.c_char_p)]

        data = struct.pack("<4I", 32, 1, 0x10DE, 7864) + bytes(range(256))
        (self.root / "driver.c").write_text("int vkCreatePipelineCache(void) { return 0; }\n")
        flags = ["-ldl"] if sys.platform == "linux" else []
        for command in (["cc", "-shared", "-fPIC", "driver.c", "-o", "driver.so"],
                        ["c++", "-std=c++20", "-shared", "-fPIC", "-I", ROOT / "native/third_party/vulkan-headers/include",
                         ROOT / "scripts/vulkan-suite-loader.cpp", *flags, "-o", "audit.so"]):
            subprocess.run(command, cwd=self.root, check=True)
        evidence = {"KE_VULKAN_SUITE_SYSTEM_LOADER": str(self.root / "driver.so"), "KE_VULKAN_SUITE_EVIDENCE": str(self.root)}
        with patch.dict(os.environ, evidence):
            create = ctypes.CDLL(str(self.root / "audit.so")).vkCreatePipelineCache
            create.argtypes = [ctypes.c_void_p] * 4
            for part in (data, b""):
                create(None, ctypes.byref(CreateInfo(17, None, 0, len(part), part)), None, None)
        trace, = self.root.glob("vulkan-*.jsonl")
        self.assertEqual([seed(data), seed(b"")], [json.loads(line) for line in trace.read_text().splitlines()])

    def test_a_start_whose_process_dies_after_its_result_is_no_pass(self):
        data = struct.pack("<4I", 32, 1, ADAPTERS[HARDWARE].vendor, 7864).ljust(500, b"x")
        cold, warm = (data, [seed(b"")], {"Passed": 1}), (data, [seed(data)], {"Passed": 1})
        for endings, ended, red in ((("crashed", "finished"), "crashed", ["cold"]), (("finished", "crashed"), "crashed", ["warm"]),
                                    (("finished", "killed"), "killed", ["warm"]), (("hung", "crashed"), "hung", ["cold", "warm"])):
            with self.subTest(endings=endings):
                record = self.cache_run((cold, warm), endings=endings)
                self.assertEqual((record["ended"], [row["test"] for row in record["failed"]]), (ended, red))
        record = self.cache_run((cold, (None, [], {})), endings=("crashed",))
        self.assertEqual((record["ended"], record["not_run"]), ("crashed", ["warm"]))

    def test_a_start_that_dies_after_a_green_console_is_no_pass(self):
        data = struct.pack("<4I", 32, 1, ADAPTERS[HARDWARE].vendor, 7864).ljust(500, b"x")
        crash = {"signal": "SIGSEGV", "process": 77, "place": "other"}
        for dying, ended, red in ((None, "passed", []), ("cold", "crashed", ["cold"]), ("warm", "crashed", ["warm"])):
            def launch(command, env, log, limit, **options):
                log.write_text("Test Run Successful.\n")
                (log.parent / "results.trx").write_text(self.results("Passed"))
                files, seen = Path(env["KE_VULKAN_PIPELINE_CACHE"]), Path(env["KE_VULKAN_SUITE_EVIDENCE"])
                before = b"".join(path.read_bytes() for path in files.iterdir())
                (files / "device.vkpipelinecache").write_bytes(data)
                (seen / "host-1.device.json").write_text(json.dumps(
                    {"Provider": "CppVulkanProvider", "Device": "CppGpuDevice", "NativeSha256": DIGEST}))
                (seen / "vulkan-1.jsonl").write_text("".join(json.dumps(row) + "\n" for row in ({"kind": "device", **T4}, seed(before))))
                if log.parent.name == dying:
                    record = Path(env["LD_DEBUG_OUTPUT"]).with_suffix(".77")
                    record.write_text("")
                    (record.parent / "core.11.77.!dotnet").write_text("memory")
                return Ending("finished", 0, 900, 9000)

            self.setUp()
            run = replace(self.bundle.runs[0], stage="cache", name="pipelines", kind="cache")
            with self.subTest(dying=dying), patch("vulkan_crash_stack.launch", launch), \
                    patch("vulkan_crash_stack.dumps_in", lambda folder: nullcontext()), \
                    patch("vulkan_crash_stack.read_dump", lambda *_: (crash, [])):
                record = run_cache(self.session, run, 120)
                self.assertEqual((record["ended"], [row["test"] for row in record["failed"]]), (ended, red))
                self.assertEqual(record["stacks"]["crashes"], [crash] if dying else [])
                self.assertIsNone(self.session.state["stopped"])

    def test_the_cache_starts_run_under_the_crash_collector_where_it_exists(self):
        for windows in (False, True):
            started = []

            def run(session, part, seconds, extra):
                started.append(part.dumps)
                return {"ended": "dropped", "outcomes": {}}

            self.setUp()
            self.bundle.windows = windows
            with self.subTest(windows=windows), patch("vulkan_hardware_run.run_tests", run):
                run_cache(self.session, replace(self.bundle.runs[0], stage="cache", name="pipelines", kind="cache"), 120)
                self.assertEqual(started, [not windows] * 2)

    def test_the_named_contract_tests_are_counted_with_those_that_did_not_run(self):
        self.case[1:3] = [f"Tests.{NAMED[0]}", f"Tests.{NAMED[0]}(compute: True)"]
        (self.root / "discovery/rings-render.jsonl").write_text(json.dumps(self.case) + "\n")
        self.assertEqual(self.run_with()["named"], {NAMED[0]: {"Passed": 1}})
        shutil.rmtree(self.root / "evidence/rings")
        self.assertEqual(self.run_with(outcome=None)["named"], {NAMED[0]: {"NotRun": 1}})

    def test_a_stage_without_time_left_is_dropped_by_name(self):
        self.session.state["deadline"] = 0
        record = run_tests(self.session, self.bundle.runs[0])
        self.assertEqual((record["ended"], record["not_run"]), ("dropped", [self.case[2]]))

    def project(self, files):
        """A test project with these sources, one of them linked in from outside it."""
        folder = self.root / "Render.Tests"
        folder.mkdir(exist_ok=True)
        (folder / "Render.Tests.csproj").write_text('<Compile Include="../shared/*.cs" Link="Shared/%(Filename)" />')
        for name, source in files.items():
            (folder / name).parent.mkdir(exist_ok=True)
            (folder / name).write_text(source)
        return folder

    def test_a_new_gpu_class_lands_in_a_stage_or_under_a_named_exclusion(self):
        source = """namespace Tests.Gpu;
            public sealed class Before {{ }}
            public sealed class {0}
            {{
                sealed class Helper
                {{
                    public void Draws() {{ }}
                }}

                [{1}]
                public void Draws() {{ }}
                [Fact]
                public void Headless() {{ }}
            }}
            """
        classes = {"RingGpuTests": "GpuFact", "NewPassGpuTests": "GpuTheory", "NewDeviceTests": "SomeNewDeviceFact(Id = 1)",
                   "MetalNewGpuTests": "GpuFact", "NewBenchGpuTests": "GpuFact", "SlowGpuTests": "GpuFact",
                   "HeadlessTests": "NativeFact", "WindowTests": "WindowsNativeFact",
                   "SharedTests": 'Trait("Category", "New"), GpuFact'}
        project = self.project({f"{'../shared/' * (name == 'SharedTests')}{name}.cs": source.format(name, attribute)
                                for name, attribute in classes.items()})
        rows = [["Render.Tests", f"Tests.Gpu.{name}.{method}", method, name] for name in classes
                for method in ("Draws", "Headless")]
        ordinary = [row for row in rows if row[3] != "SlowGpuTests"]
        taken = [row for row in rows if row[3] == "RingGpuTests"]
        rest, left = remaining(rows, ordinary, taken, gpu_facts(project))
        self.assertEqual([row[1] for row in rest], ["Tests.Gpu.NewPassGpuTests.Draws", "Tests.Gpu.NewDeviceTests.Draws",
                                                    "Tests.Gpu.SharedTests.Draws"])
        self.assertEqual({name: [row[3] for row in found] for name, found in left.items() if found},
                         {"tests of other backends": ["MetalNewGpuTests"], "cost and bench": ["NewBenchGpuTests"],
                          BY_CATEGORY: ["SlowGpuTests"]})
        self.assertEqual([run.rest for run in runs("") if run.rest][-1], ".")

    def test_a_gpu_fact_that_matches_no_discovered_test_ends_the_preparation(self):
        with self.assertRaisesRegex(ValueError, r"Tests\.Gpu\.LostTests\.Draws"):
            remaining([["Render.Tests", "Tests.Gpu.Other.Draws", "", ""]], [], [], {"Tests.Gpu.LostTests.Draws": "GpuFact"})
        for source in ("[GpuFact]\n    void Hidden() { }\n    [Fact]\n    public void Headless() { }\n",
                       "[GpuFact]\n    void Hidden() { }\n"):
            with self.subTest(source=source), self.assertRaisesRegex(ValueError, "Odd.cs"):
                gpu_facts(self.project({"Odd.cs": f"namespace Tests;\nclass Odd\n{{\n    {source}}}\n"}))

    def test_the_archive_counts_what_every_run_selects(self):
        rest = ["Render.Tests", "Tests.Pass.Case", "Case", "2"]
        first = self.bundle.runs[0]
        self.bundle.facts["native_cases"] = [{}, {}, {}]
        for pattern in (".", "Nothing"):
            with self.subTest(pattern=pattern), \
                    patch("vulkan_hardware_bundle.gpu_facts", lambda project: {rest[1]: "GpuFact"}), \
                    patch("vulkan_hardware_bundle.list_cases", lambda bundle, run:
                          [self.case, rest] if run.stage == "all" else [self.case]):
                shutil.rmtree(self.root / "discovery")
                self.bundle.runs = [first, replace(first, stage="passes", name="others", rest=pattern),
                                    replace(first, name="native", kind="native"),
                                    replace(first, stage="window", name="smoke", kind="window")]
                if pattern == "Nothing":
                    self.assertRaisesRegex(ValueError, "passes/others selects no test", write_inventories, self.bundle)
                else:
                    self.assertEqual(write_inventories(self.bundle)[1], {
                        "rings/render": 1, "passes/others": 1, "rings/native": 3, "window/smoke": 4})

    def test_the_loader_of_each_system_finds_the_layer_beside_its_manifest(self):
        for library, given, packed in (
                ("VkLayer_khronos_validation.dll", ".\\VkLayer_khronos_validation.dll", ".\\VkLayer_khronos_validation.dll"),
                ("libVkLayer_khronos_validation.so", "../../../lib/libVkLayer_khronos_validation.so",
                 "./libVkLayer_khronos_validation.so")):
            with self.subTest(library=library), tempfile.TemporaryDirectory() as folder:
                sdk, target = Path(folder), Path(folder, "tools/layer")
                (sdk / library).write_bytes(b"layer")
                (sdk / "sdk.json").write_text(json.dumps({"layer": {"library_path": given, "api_version": "1.4.363"}}))
                copy_layer(sdk / "sdk.json", sdk / library, target)
                manifest = json.loads((target / "VkLayer_khronos_validation.json").read_text())
                self.assertEqual(manifest["layer"]["library_path"], packed)
                self.assertTrue((target / library).is_file())

    def test_a_test_that_another_system_runs_is_counted_there_and_lands_in_no_run_here(self):
        rows = {name: ["Render.Tests", f"Tests.{name}.Case", "Case", name] for name in ("Depth", "Temporal", "Rest")}
        first = self.bundle.runs[0]
        depth = replace(first, stage="passes", name="depth", rest="Depth|Temporal")
        others, core = replace(first, stage="passes", name="others", rest="."), replace(first, stage="temporal", name="core")
        listed = {"all": [self.case, *rows.values()], "rings": [self.case], "temporal": [rows["Temporal"]]}
        self.bundle.runs, self.bundle.facts["native_cases"] = [first, depth], []
        with patch("vulkan_hardware_bundle.gpu_facts", lambda project: {row[1]: "GpuFact" for row in rows.values()}), \
                patch("vulkan_hardware_bundle.list_cases", lambda bundle, run: listed[run.stage]):
            shutil.rmtree(self.root / "discovery")
            planned, selected, _, left = write_inventories(self.bundle, [others, core])
            self.assertEqual([run["name"] for run in planned], ["render", "depth"])
            self.assertEqual(selected, {"rings/render": 1, "passes/depth": 1})
            self.assertEqual(left, {"passes/others": 1, "temporal/core": 1})
            shutil.rmtree(self.root / "discovery")
            with self.assertRaisesRegex(ValueError, r"Tests\.Rest\.Case"):
                write_inventories(self.bundle, [core])

    def test_the_passes_players_see_most_run_before_the_others(self):
        names = [run.name for run in runs("") if run.rest]
        motion = next(run for run in runs("") if run.name == "motion")
        self.assertEqual(names, ["scene", "world", "screen", "motion", "depth", "others"])
        for name in ("MotionTargetGpuTests", "MotionTargetLifecycleGpuTests", "FarFromOriginGoldenTests"):
            self.assertRegex(f"KhaozEngine.Tests.Gpu.{name}", motion.rest)
        # Nothing selects a run of the remaining facts but the facts themselves.
        (_, rows), = [split(motion, [["Render.Tests", "Tests.Motion.Case", "Case", "1"]])[0]]
        part, _ = split(motion, rows)[0]
        self.assertEqual(part.selection, "FullyQualifiedName=Tests.Motion.Case")

    def test_no_test_goes_on_after_the_clock_and_the_window_gets_its_time(self):
        self.session.state["deadline"] = time.time() + 300
        rings, last = self.bundle.runs[0], replace(self.bundle.runs[0], stage="temporal", minutes=15)
        late = time.monotonic() + 900
        self.assertLessEqual(share(self.session, last, late) + GRACE_SECONDS, 300)
        self.assertGreater(share(self.session, last, late), 200)
        self.bundle.runs.append(replace(rings, stage="window", name="smoke", kind="window"))
        self.assertLessEqual(share(self.session, rings, late) + GRACE_SECONDS, 300 - 155)
        (self.root / "evidence/window/smoke").mkdir(parents=True)
        (self.root / "evidence/window/smoke/run.json").touch()
        self.assertGreater(share(self.session, rings, late), 200)

    def test_minutes_that_one_run_leaves_over_go_to_the_next(self):
        first, second = (replace(self.bundle.runs[0], name=name, minutes=minutes) for name, minutes in (("a", 9), ("b", 3)))
        parts = [replace(first, name=f"c-{number}", group="c", minutes=2) for number in (1, 2)]
        self.assertEqual(ends_of([first, second, *parts], 100),
                         {("rings", "a"): 640, ("rings", "b"): 820, ("rings", "c"): 940})
        with patch("vulkan_hardware_run.time.monotonic", lambda: 160):
            self.assertEqual(share(self.session, second, 820), 660)

    def test_a_case_that_hangs_alone_leaves_the_others_of_its_group_their_time(self):
        run = replace(self.bundle.runs[0], group="loss", dumps=True)
        with patch("vulkan_hardware_run.time.monotonic", lambda: 0):
            self.assertEqual([share(self.session, run, end) for end in (180, 45)], [60, 45])

    def test_only_the_sample_is_cut_short_on_software(self):
        self.session.state["kind"] = REHEARSAL
        run, late = self.bundle.runs[0], time.monotonic() + 540
        for changes, seconds in (({}, 540), ({"rest": "."}, 90), ({"group": "others"}, 90)):
            with self.subTest(changes=changes):
                self.assertAlmostEqual(share(self.session, replace(run, **changes), late), seconds, delta=5)

    def test_red_tests_are_repeated_for_a_short_time_after_the_clock(self):
        self.session.state["deadline"] = time.time()
        failed = {"failed": [{"method": "Tests.Ring"}]}
        folder = self.root / "evidence/rings/render"
        folder.mkdir(parents=True)
        (folder / "run.json").write_text(json.dumps(failed))
        seconds = []
        with patch("vulkan_hardware_run.run_tests", lambda session, run, limit: seconds.append(limit)):
            recheck(self.session, replace(self.bundle.runs[0], stage="recheck", name="managed", minutes=5))
        self.assertEqual(len(seconds), 1)
        self.assertTrue(20 < seconds[0] <= RECHECK_SECONDS - GRACE_SECONDS)

    def test_the_first_process_of_a_split_run_takes_the_named_classes(self):
        rows = [["Render.Tests", f"Tests.{name}.Case", f"{name}.Case", name] for name in ("Rare", "Usual", "Odd", "Common")]
        parts = split(replace(Run(**{**self.bundle.facts["runs"][0], "systems": ("linux",)}), parts=2,
                              first=r"\.(Usual|Common)$"), rows)
        self.assertEqual([[row[3] for row in dealt] for _, dealt in parts], [["Common", "Usual"], ["Odd", "Rare"]])

    def test_a_long_run_deals_every_test_to_exactly_one_process(self):
        rows = [["Render.Tests", f"Tests.C{group}.Case{number}", f"{group}.{number}", str(number)]
                for group in range(5) for number in range(group + 1)]
        parts = split(replace(Run(**{**self.bundle.facts["runs"][0], "systems": ("linux",)}), parts=3), rows)
        self.assertEqual(sorted(row for _, dealt in parts for row in dealt), sorted(rows))
        self.assertEqual([len(dealt) for _, dealt in parts], [5, 5, 5])
        for part, dealt in parts:
            self.assertEqual({row[1].rpartition(".")[0] for row in dealt},
                             set(re.findall(r"FullyQualifiedName~(Tests\.C\d)\.", part.selection)))

    def test_a_window_names_the_route_that_the_opened_device_reports(self):
        fence, seen = "VK_EXT_swapchain_maintenance1", {}
        window = replace(self.bundle.runs[0], stage="window", name="smoke", kind="window")
        for loader, features, route, failure in (
                ("archive", {"presentFence": fence, "presentQueueIdle": False}, FENCE, []),
                ("machine", {"presentFence": None, "presentQueueIdle": True}, IDLE, []),
                ("archive", {"presentFence": None, "presentQueueIdle": True}, IDLE, ["route:queue idle"]),
                ("machine", {"presentFence": fence, "presentQueueIdle": False}, FENCE, ["route:present fence"]),
                ("machine", {"presentFence": None, "presentQueueIdle": False}, None, ["route:unknown"])):
            def launch(command, env, log, seconds, **options):
                seen.update(env)
                Path(command[-1]).write_text(json.dumps({"deviceFeatures": features}))
                return Ending("finished", 0, 1, 9000)

            with self.subTest(loader=loader, features=features), patch("vulkan_hardware_run.launch", launch):
                row = open_window(self.session, window, f"cpp-sdl-{loader}", self.root, 30)
                self.assertEqual((row["route"], row["expected"]), (route, ROUTES[HARDWARE, "linux"][loader]))
                self.assertEqual([entry for entry in row["failures"] if entry.startswith("route:")], failure)
                self.assertEqual(seen["KHAOZ_NATIVE_VULKAN_LOADER"], str(self.bundle.loaders[loader]))
                self.assertEqual("LD_LIBRARY_PATH" in seen, loader == "archive")
                seen.clear()

    def test_only_a_machine_on_which_no_backend_opens_a_window_leaves_it_untested(self):
        managed, ours = {"failures": [], "opened": True}, {"failures": [], "opened": True}
        closed = {"failures": ["exit:1", "error:open"], "opened": False}
        astray = {"failures": ["route:queue idle"], "opened": True}
        window = replace(self.bundle.runs[0], stage="window", name="smoke", kind="window")
        for name, first, cpp, ended, red in (("all open", managed, ours, "passed", 0), ("only ours open", closed, ours, "passed", 0),
                                             ("ours closed", managed, closed, "failed", 4),
                                             ("another route", managed, astray, "failed", 4),
                                             ("none opens", closed, closed, "unavailable", 0)):
            opened = []

            def open_one(session, run, window, folder, seconds):
                opened.append(window)
                return {**(first if window.startswith("managed") else cpp), "window": window, "peak_mb": 1, "route": None}

            with self.subTest(name=name):
                self.setUp()
                with patch("vulkan_hardware_run.surface_maintenance", lambda *_: False), \
                        patch("vulkan_hardware_run.open_window", open_one):
                    record = run_window(self.session, window)
                self.assertEqual((record["ended"], len(record["failed"])), (ended, red))
                self.assertEqual(record["not_run"], list(windows("linux")) if ended == "unavailable" else [])
                self.assertEqual(opened, ["managed-silk-archive", "cpp-silk-archive", "cpp-sdl-archive", "cpp-silk-machine",
                                          "cpp-sdl-machine"])

    def test_windows_opens_one_round_because_it_has_one_loader(self):
        self.assertEqual(windows("windows"), ("cpp-silk-machine", "cpp-sdl-machine"))

    def test_every_round_of_windows_fits_what_the_other_stages_leave(self):
        for system in SYSTEMS:
            with self.subTest(system=system):
                count = len(windows(system)) + 1
                self.assertGreaterEqual(window_seconds(count), 30)
                self.assertLess(count * window_seconds(count) + 2 * QUERY_SECONDS, WINDOW_RESERVE)

    def test_a_machine_expects_the_routes_it_stands_for(self):
        self.bundle.facts.update(images=[], source={"commit": "a" * 40},
                                 qualification={"sha256": DIGEST, "producer": {"run": 1}})
        kept = patch("vulkan_hardware_run.keep_gpu_on", lambda: True)
        kept.start()
        self.addCleanup(kept.stop)
        for kind, fences, routes in ((HARDWARE, False, {"archive": FENCE, "machine": IDLE}),
                                     (REHEARSAL, False, {"archive": IDLE, "machine": IDLE}),
                                     (REHEARSAL, True, {"archive": FENCE, "machine": FENCE})):
            with self.subTest(kind=kind, fences=fences):
                shutil.rmtree(self.root / "evidence")
                begin(self.bundle, kind, 15, fences=fences)
                self.assertEqual(Session(self.bundle).state["routes"], routes)
                self.assertEqual(Session(self.bundle).state["gpu_kept_on"], True if kind == HARDWARE else None)

    def test_no_pass_starts_with_the_pipelines_of_an_earlier_one(self):
        self.bundle.facts.update(images=[], source={"commit": "a" * 40},
                                 qualification={"sha256": DIGEST, "producer": {"run": 1}})
        old = self.bundle.pipelines / "candidate/old.bin"
        old.parent.mkdir(parents=True)
        old.touch()
        shutil.rmtree(self.root / "evidence")
        begin(self.bundle, REHEARSAL, 15)
        self.assertFalse(self.bundle.pipelines.exists())

    def test_a_picture_without_a_reference_is_not_compared(self):
        reference = self.root / "evidence/goldens/reference-2/run.json"
        reference.parent.mkdir(parents=True)
        reference.write_text(json.dumps({"unfinished": ["Tests.Golden.Late"]}))
        compare = replace(self.bundle.runs[0], stage="goldens", name="compare-2", golden="compare")
        self.assertEqual(unrecorded(self.bundle, compare), ["Tests.Golden.Late"])
        reference.write_text(json.dumps({"unfinished": [f"Tests.{TRACED}", "Tests.Golden.Late"]}))
        self.assertEqual(unrecorded(self.bundle, compare), [f"Tests.{TRACED}", "Tests.Golden.Late", f"Tests.{TRACE}"])

    def test_the_trace_of_a_golden_scene_compares_with_the_reference_of_its_own_machine(self):
        planned = {run.name: run for run in runs("FullyQualifiedName~.Golden&Category!=Diagnostic") if run.stage == "goldens"}
        self.assertNotIn(TRACE, planned["reference"].selection)
        self.assertTrue(planned["compare"].selection.startswith(
            f"(FullyQualifiedName~.Golden&Category!=Diagnostic|(FullyQualifiedName~.{TRACE}))&"))
        # Its picture comes from the process with the same number.
        rows = [["Render.Tests", f"Tests.Gpu.{method}", method, method] for method in (TRACE, TRACED, "WaterGoldenTests.Water")]
        dealt = [[row[1] for row in part] for _, part in split(planned["compare"], rows)]
        self.assertEqual(dealt, [[f"Tests.Gpu.{TRACE}", f"Tests.Gpu.{TRACED}"], ["Tests.Gpu.WaterGoldenTests.Water"]])

    def test_the_workflow_cannot_make_a_run_write_the_committed_goldens(self):
        with patch.dict("os.environ", {"KE_UPDATE_GOLDENS": "1", "KE_VULKAN_GOLDEN_RECORD": "1"}):
            env = environment(self.bundle, self.bundle.runs[0], HARDWARE)
        self.assertFalse({"KE_UPDATE_GOLDENS", "KE_VULKAN_GOLDEN_RECORD"} & set(env))

    def test_paired_runs_use_the_managed_renderer_even_outside_the_golden_suite(self):
        for provider, kind, golden in (("candidate", "tests", ""), ("control", "recheck", ""),
                                       ("control", "tests", "record"), ("candidate", "tests", "compare"),
                                       ("stock", "tests", "")):
            with self.subTest(provider=provider, kind=kind, golden=golden), patch.dict(
                    "os.environ", {"KE_RENDERER": "native"}):
                run = replace(self.bundle.runs[0], provider=provider, kind=kind, golden=golden)
                env = environment(self.bundle, run, HARDWARE)
                self.assertEqual(None if provider == "stock" else "managed", env.get("KE_RENDERER"))


class MemoryTests(unittest.TestCase):
    def run_beside(self, free_mb, sleep, **options):
        class Tree(LinuxTree):
            def free_mb(self):
                return free_mb

            def used_mb(self):
                return 700

            def kernel_kills(self):
                return 0

        with tempfile.TemporaryDirectory() as folder:
            return launch([sys.executable, "-c", f"import time; time.sleep({sleep})"], dict(os.environ),
                          Path(folder) / "log", 50, tree=Tree, **options)

    def test_a_process_is_stopped_before_the_machine_runs_out_of_memory(self):
        self.assertEqual(self.run_beside(9000, 0)[:3], ("finished", 0, 700))
        self.assertEqual(self.run_beside(1000, 60).how, "killed")
        self.assertEqual(self.run_beside(1, 0.7, reserve_mb=0)[:2], ("finished", 0))

    @unittest.skipUnless(sys.platform == "linux", "reads /proc")
    def test_the_memory_of_child_processes_counts(self):
        child = "block = bytearray(300 << 20); import time; time.sleep(1)"
        parent = f"import subprocess, sys; subprocess.run([sys.executable, '-c', {child!r}])"
        with tempfile.TemporaryDirectory() as folder:
            ending = launch([sys.executable, "-c", parent], dict(os.environ), Path(folder) / "log", 50)
        self.assertGreater(ending.peak_mb, 300)


class VerdictTests(unittest.TestCase):
    needed = ()

    def setUp(self):
        needs = patch("vulkan_hardware_verdict.required", lambda system: self.needed)
        needs.start()
        self.addCleanup(needs.stop)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)

    def evidence(self, kind, *, system="linux", failed=(), not_run=(), repeat=None,
                 provider="candidate", watched=None, validation=(), ended="finished", passed=1,
                 open_issues=(), reason="differs", skipped=(), unproven=0, window=False, windows_seen=(), alone=False,
                 stopped=None, most_instances=0, reloads=None, selected=2, named=None, starts=(),
                 stacks=None, cache_bytes=None, elsewhere=None):
        folder = self.folder if alone else self.folder / f"{ARTIFACTS[kind]}{system}"
        run = {"stage": "rings", "name": "render", "kind": "tests", "provider": provider}
        self.write(folder / "bundle.json", {
            "system": system, "left_out": {}, "elsewhere": elsewhere or {},
            "selected": {"rings/render": 2, "window/smoke": len(windows(system))},
            "runs": [run, {"stage": "window", "name": "smoke", "kind": "window", "provider": "candidate"}][:1 + window],
            "open_issues": list(open_issues),
            "source": {"commit": "a" * 40}, "qualification": {"sha256": DIGEST, "producer": {"run": 1}}})
        self.write(folder / "session.json", {"kind": kind, "stopped": stopped, "validation": True, "adapter": T4,
                                             "driver_reloads": reloads})
        rows = [{"test": test, "method": test, "reason": reason} for test in failed]
        self.write(folder / "rings/render/run.json", {
            "stage": "rings", "run": "render", "provider": provider, "ended": ended, "selected": selected,
            "named": named or {}, "starts": list(starts), "stacks": stacks,
            "cache_bytes": cache_bytes,
            "outcomes": {"Passed": passed}, "unproven": unproven, "windows": list(windows_seen),
            "most_instances": most_instances,
            "surface_maintenance": {"machine": False, "archive": True} if windows_seen else None,
            "skipped": [{"test": test, "reason": "needs a flag"} for test in skipped],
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
        self.assertEqual(ended.stderr, b"")
        self.assertEqual(json.loads((self.folder / "receipt.json").read_text())["class"], REHEARSAL)

    def test_a_system_without_evidence_is_no_pass(self):
        self.evidence(HARDWARE)
        self.assertTrue(self.judge(HARDWARE)["good"])
        self.assertFalse(self.judge(HARDWARE, ("linux", "windows"))["good"])

    def test_the_only_artifact_of_a_run_is_found_without_a_folder_of_its_own(self):
        self.evidence(HARDWARE, alone=True)
        self.assertTrue(self.judge(HARDWARE)["good"])
        self.assertFalse(self.judge(REHEARSAL)["good"])
        self.assertEqual([seen["conclusion"] for seen in self.judge(HARDWARE, ("windows", "linux"))["systems"]],
                         ["no evidence", "clean"])

    def test_the_summary_says_why_a_run_stopped_and_how_many_instances_a_process_opened(self):
        held = {"opened": 40, "loads": 1, "unloads": 0, "refused": None, "unloaded": {}}
        self.evidence(HARDWARE, stopped="rings/render reported DRIVER_LOST", most_instances=26, reloads={
            "kept": held, "unloading": {"opened": 27, "loads": 27, "unloads": 27, "refused": -9,
                                        "unloaded": {"libGLX_nvidia.so.580": 27}}})
        receipt = self.judge(HARDWARE)
        self.assertFalse(receipt["good"])
        text = "\n".join(table(receipt["systems"][0], HARDWARE))
        self.assertIn("Conclusion: **stopped**, rings/render reported DRIVER_LOST. Tests that ran before that: 1", text)
        self.assertIn("One process opened up to 26 Vulkan instances, in rings/render.", text)
        self.assertIn("With the loader's switch: 40 instances, 1 loads and 0 unloads of the driver, unloaded libraries: none. "
                      "Without it: 27 instances, 27 loads and 27 unloads of the driver, then no more (-9), "
                      "unloaded libraries: libGLX_nvidia.so.580 27 times.", text)

    def test_a_machine_that_was_not_fit_for_a_pass_is_named_only_if_no_test_ran(self):
        for reason, cause in ((DRIVER_MISSING, "the install of the graphics driver failed or took too long"),
                              (LAYER_MISSING, "the validation layer did not load")):
            for kind in (HARDWARE, REHEARSAL):
                for passed, conclusion in ((0, f"no test ran, {cause}"), (1, "stopped")):
                    with self.subTest(reason=reason, kind=kind, passed=passed):
                        self.setUp()
                        self.evidence(kind, stopped=f"{reason}, and more about it", passed=passed)
                        # The test that names the adapter ran too.
                        folder = self.folder / f"{ARTIFACTS[kind]}linux"
                        facts, record = (json.loads((folder / name).read_text())
                                         for name in ("bundle.json", "rings/render/run.json"))
                        facts["runs"].insert(0, {**facts["runs"][0], "stage": "adapter", "name": "report"})
                        facts["selected"]["adapter/report"] = 1
                        self.write(folder / "bundle.json", facts)
                        self.write(folder / "adapter/report/run.json",
                                   {**record, "stage": "adapter", "run": "report", "outcomes": {"Passed": 1}})
                        receipt = self.judge(kind)
                        self.assertEqual((receipt["good"], receipt["systems"][0]["conclusion"]), (False, conclusion))
                        self.assertIn(f"Conclusion: **{conclusion}**, {reason}, and more about it. Tests that ran before "
                                      f"that: {passed}", "\n".join(table(receipt["systems"][0], kind)))

    def test_the_summary_counts_each_group_and_the_named_tests(self):
        self.evidence(HARDWARE, failed=["Tests.Ring"], passed=3, not_run=["Tests.Late"], selected=5,
                      named={NAMED[0]: {"Passed": 2, "NotRun": 1}})
        folder = self.folder / f"{ARTIFACTS[HARDWARE]}linux"
        facts = json.loads((folder / "bundle.json").read_text())
        run, record = facts["runs"][0], json.loads((folder / "rings/render/run.json").read_text())
        facts["runs"] = [{**run, "name": name} for name in ("render-1", "render-2", "render-fixture")]
        facts["selected"]["rings/render-fixture"] = 4
        self.write(folder / "bundle.json", facts)
        for name in ("render-1", "render-2"):
            self.write(folder / f"rings/{name}/run.json", record)
        result = self.judge(HARDWARE)["systems"][0]
        self.assertEqual(result["groups"], {
            "rings/render": {"selected": 10, "reached": 8, "passed": 6, "failed": 2, "skipped": 0, "not_reached": 2},
            "rings/render-fixture": {"selected": 4, "reached": 0, "passed": 0, "failed": 0, "skipped": 0, "not_reached": 4}})
        text = "\n".join(table(result, HARDWARE))
        self.assertIn("| rings/render | 10 | 8 | 6 | 2 | 0 | 2 |", text)
        self.assertIn(f"| {NAMED[0]} | 4 | 0 | 2 |", text)
        self.assertIn(f"| {NAMED[1]} | 0 | 0 | 0 |", text)

    def test_the_summary_shows_both_starts_of_the_cache_run(self):
        cold = {"start": "cold", "ended": "finished", "seconds": 9.5, "bytes": 500, "vendor": 0x10DE, "seeds": [[0, 0, "00"]],
                "failures": []}
        self.evidence(HARDWARE, starts=[cold, {**cold, "start": "warm", "seconds": 4.5, "seeds": [[500, 0, "11"], [500, -3, "11"]],
                                               "failures": ["the driver did not take it"]}])
        text = "\n".join(table(self.judge(HARDWARE)["systems"][0], HARDWARE))
        self.assertIn("| cold | 9.5 s | 500 | 0x10DE | 0 bytes, taken | ok |", text)
        self.assertIn("| warm | 4.5 s | 500 | 0x10DE | 500 bytes, taken, 500 bytes, -3 | the driver did not take it |", text)

    def test_a_plan_that_leaves_tests_to_the_other_system_says_so(self):
        for left, note in (({"passes/others": 528, "temporal/core": 443},
                            "This plan is **not everything**. It has 2 tests and leaves 971 to the pass on the other system: "
                            "528 in passes/others, 443 in temporal/core."), ({}, None)):
            with self.subTest(left=left):
                self.setUp()
                self.evidence(HARDWARE, elsewhere=left)
                result = self.judge(HARDWARE)["systems"][0]
                text = "\n".join(table(result, HARDWARE))
                self.assertEqual((result["conclusion"], result["elsewhere"]), ("clean", left))
                self.assertIn(note, text) if note else self.assertNotIn("not everything", text)

    def test_the_summary_shows_the_cache_that_a_run_started_with(self):
        for seen, text in (({"first": 0, "last": 5000}, "0, 5000 bytes"), (None, "not recorded")):
            with self.subTest(seen=seen):
                self.setUp()
                self.evidence(HARDWARE, cache_bytes=seen)
                lines = table(self.judge(HARDWARE)["systems"][0], HARDWARE)
                self.assertTrue(next(line for line in lines if line.startswith("| rings/render | f")).endswith(f"| {text} |"))

    def test_the_summary_says_where_each_case_crashed(self):
        crash = {"signal": "SIGSEGV", "process": 77, "place": "unloaded code: libGLX_nvidia.so.0+0x123"}
        for name, ended, stacks, line in (
                ("crash", "crashed", {"driver_kept": False, "crashes": [crash]},
                 "crashed | no | SIGSEGV in unloaded code: libGLX_nvidia.so.0+0x123, stack-77.txt |"),
                ("no stack", "crashed", {"driver_kept": False, "crashes": [{**crash, "place": "unknown", "error": "no gdb"}]},
                 "crashed | no | SIGSEGV in unknown, stack-77.txt, no gdb |"),
                ("no dump", "crashed", {"driver_kept": False, "crashes": [], "error": "no core dump: sudo"},
                 "crashed | no | no core dump: sudo |"),
                ("no dump and no reason", "crashed", {"driver_kept": False, "crashes": []}, "crashed | no | no core dump |"),
                ("no crash", "finished", {"driver_kept": True, "crashes": [], "unread": 0}, "finished | yes | none |"),
                ("another process crashed", "finished", {"driver_kept": True, "crashes": [], "unread": 2},
                 "finished | yes | 2 dumps of unknown processes deleted unread |")):
            with self.subTest(name=name):
                self.setUp()
                self.evidence(HARDWARE, ended=ended, stacks=stacks)
                self.assertIn(f"| rings/render | {line}", "\n".join(table(self.judge(HARDWARE)["systems"][0], HARDWARE)))

    def test_a_run_that_a_pass_needs_is_named_when_it_is_missing_or_cut_short(self):
        for name, needed, evidence, reasons in (
                ("complete", ("rings/render",), {}, {}),
                ("not in the archive", ("rings/render", "rings/contracts"), {}, {"rings/contracts": "is not in the archive"}),
                ("no record", ("window/smoke",), {"window": True}, {"window/smoke": "ended never started, 4 of 4 not run"}),
                ("cut short", ("rings/render",), {"ended": "limit", "not_run": ["Tests.Late"]},
                 {"rings/render": "ended limit, 1 of 2 not run"})):
            with self.subTest(name=name):
                self.setUp()
                self.needed = needed
                self.evidence(HARDWARE, **evidence)
                receipt = self.judge(HARDWARE)
                result = receipt["systems"][0]
                self.assertEqual((receipt["good"], result["conclusion"]), (not reasons, "incomplete" if reasons else "clean"))
                self.assertEqual(result["unfinished"], reasons)
                text = "\n".join(table(result, HARDWARE))
                self.assertIn(f"What a pass has to finish is **{'not complete' if reasons else 'complete'}**", text)
                for run, reason in reasons.items():
                    self.assertIn(f"- {run} {reason}", text)
        self.setUp()
        self.needed = ("rings/render", "rings/contracts")
        self.evidence(REHEARSAL)
        self.assertFalse(self.judge(REHEARSAL)["good"])

    def test_a_dropped_test_is_no_pass(self):
        self.evidence(HARDWARE, not_run=["Tests.Ring"])
        self.assertFalse(self.judge(HARDWARE)["good"])

    def test_a_run_that_proved_nothing_is_no_pass(self):
        for name, evidence, conclusion in (
                ("every test skipped", {"passed": 0, "skipped": ["Tests.Ring", "Tests.Late"]}, "incomplete"),
                ("one test skipped", {"skipped": ["Tests.Late"]}, "incomplete"),
                ("nothing ran", {"passed": 0}, "incomplete"),
                ("the window stage left no record", {"window": True}, "incomplete"),
                ("the process died after its last test", {"ended": "crashed", "passed": 2}, "a test process crashed"),
                ("the process was killed", {"ended": "killed", "passed": 2}, "incomplete")):
            with self.subTest(name=name):
                self.evidence(HARDWARE, **evidence)
                receipt = self.judge(HARDWARE)
                self.assertFalse(receipt["good"])
                self.assertEqual(receipt["systems"][0]["conclusion"], conclusion)
        self.evidence(HARDWARE, window=True)
        self.assertEqual(self.judge(HARDWARE)["systems"][0]["runs"][1]["not_run"], 4)
        self.evidence(REHEARSAL, passed=0)
        self.assertFalse(self.judge(REHEARSAL)["good"])

    def test_the_summary_names_skipped_tests_and_runs_without_a_device_report(self):
        self.evidence(HARDWARE, skipped=["Tests.Late"], unproven=2)
        text = "\n".join(table(self.judge(HARDWARE)["systems"][0], HARDWARE))
        self.assertIn("| Tests.Late | rings/render | needs a flag |", text)
        self.assertIn("2 of 2 in rings/render", text)

    def test_a_window_that_is_closed_or_on_another_route_fails_every_kind_of_run(self):
        row = {"window": "cpp-sdl-machine", "route": IDLE, "expected": IDLE, "fence": None, "failures": []}
        astray = {**row, "route": FENCE, "fence": "VK_KHR_swapchain_maintenance1", "failures": ["route:present fence"]}
        for kind in (HARDWARE, REHEARSAL):
            for name, evidence, good in (
                    ("open", {"ended": "passed", "windows_seen": [row]}, True),
                    ("another route", {"ended": "failed", "windows_seen": [row, astray], "failed": [astray["window"]]}, False),
                    ("no backend opens one", {"ended": "unavailable", "passed": 0, "not_run": [row["window"]],
                                              "windows_seen": [{**row, "route": None, "failures": ["error:open"]}]}, False)):
                with self.subTest(kind=kind, name=name):
                    self.evidence(kind, **evidence)
                    self.assertEqual(self.judge(kind)["good"], good)
        self.evidence(HARDWARE, ended="failed", windows_seen=[row, astray], failed=[astray["window"]])
        text = "\n".join(table(self.judge(HARDWARE)["systems"][0], HARDWARE))
        self.assertIn("| cpp-sdl-machine | queue idle | queue idle | ok |", text)
        self.assertIn("| cpp-sdl-machine | present fence, VK_KHR_swapchain_maintenance1 | queue idle | route:present fence |", text)
        self.assertIn("machine offers no present fences, archive offers present fences", text)

    def test_nothing_excuses_a_red_native_case(self):
        self.evidence(HARDWARE, system="windows", failed=["gpu.Device.LegacyRoutesRefuseDestroyedAndWrongKindOwners"],
                      reason="finished, exit 1")
        receipt = self.judge(HARDWARE, ("windows",))
        self.assertFalse(receipt["good"])
        self.assertEqual(receipt["systems"][0]["runs"][0]["failed"][0]["cause"], OPEN)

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

    def test_a_fault_in_many_pictures_is_marked_as_well(self):
        for faulty in (20, 45, 60, 158):
            with self.subTest(faulty=faulty):
                self.setUp()
                committed = self.folder / "checkout/KhaozEngine.Render.Tests/Gpu/goldens"
                grids = self.folder / f"{ARTIFACTS[HARDWARE]}linux/goldens/grids"
                for path in (committed, grids):
                    path.mkdir(parents=True)
                self.evidence(HARDWARE)
                for number in range(158):
                    (committed / f"scene{number}.txt").write_text("0.5\n")
                    (grids / f"scene{number}.txt").write_text(f"{0.8 if number < faulty else 0.502}\n")
                receipt, text = verdict(self.folder, HARDWARE, ["linux"], self.folder / "checkout")
                self.assertEqual(sum(row["look"] for row in receipt["systems"][0]["golden_distances"]), faulty)
                self.assertIn(f"{faulty} of 158 lie more than 0.01 away, the farthest 0.3.", text)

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
