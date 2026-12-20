"""Gate 3 joins successful route evidence at one source and binary identity."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import runpy
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
from packed_gpu_gate import collect, required_rows
from packed_gpu_gate_distribution import cell
from packed_gpu_assets import LIBRARIES
from packed_gpu_gate_host import REPO, Run, workflow
from packed_gpu_gate_physical import Physical
from packed_gpu_gate_suites import portability, vulkan
from vulkan_suite_lifecycle import EXPECTED_VALIDATION_ERROR

SOURCE = dict(commit="a" * 40, tree="b" * 40, native_inputs="c" * 40)
BRANCH = "feature/fixture"
PACKAGE = dict(id="KhaozEngine.Native", version="1.0.0", sha256="d" * 64)
IMAGE = dict(sha256="e" * 64, abi=1, rid="osx-arm64")


def hosted(rows):
    runs = {}
    for number, row in enumerate(rows, 1):
        if row.route not in runs:
            run = dict(id=number, path=workflow(row.route), repository=dict(full_name=REPO), event="workflow_dispatch",
                       head_sha=SOURCE["commit"], head_branch=BRANCH, run_attempt=1,
                       status="completed", conclusion="success")
            runs[row.route] = Run(run, [], [])
        route = runs[row.route]
        jobs = {job["name"]: job for job in route.jobs}
        if row.job not in jobs:
            jobs[row.job] = dict(name=row.job, id=1000 + number, status="completed", conclusion="success",
                                 run_id=route.info["id"], run_attempt=1, head_sha=SOURCE["commit"],
                                 runner_group_name="GitHub Actions", labels=[row.runner or "ubuntu-26.04"],
                                 started_at="2026-01-01T01:00:00Z", completed_at="2026-01-01T02:00:00Z", steps=[])
            route.jobs.append(jobs[row.job])
        job = jobs[row.job]
        for step in row.steps:
            if not any(item["name"] == step for item in job["steps"]):
                job["steps"].append(dict(name=step, conclusion="success", status="completed"))
        for name in row.artifacts:
            if not any(item["name"] == name for item in route.artifacts):
                route.artifacts.append(dict(name=name, id=10000 * number + len(route.artifacts), expired=False,
                                            digest="sha256:" + "1" * 64, created_at="2026-01-01T01:30:00Z",
                                            workflow_run=dict(id=route.info["id"], head_sha=SOURCE["commit"],
                                                              head_branch=BRANCH)))
    return runs


def cocoa(scenario):
    resize = scenario == "retina-resize"
    phases = ("first-visible", "resized") if resize else ("before-close", "after-reopen")
    held = dict(drawable=5, serial=8, held=1, completed=0, called=0, drainReleased=0)
    events = [dict(attempt="admitted-present", drawable=held),
              dict(attempt="owner-dispose", drawable=held, admissionClosed=True,
                   nativeOperation="MTLCommandBuffer.presentCompletion", outcome="CloseInconclusive"),
              dict(attempt="retired", drawable=dict(held, held=0, called=1, completed=1, drainReleased=1)),
              dict(attempt="owner-retry", outcome="definitive", host=dict(layerAttached=0))]
    frames = []
    for index, phase in enumerate(phases):
        width = 640 + 384 * index if resize else 640
        frames.append(dict(phase=phase, framebufferWidth=width, framebufferHeight=480,
                           host=dict(scale=2, layerWidth=width, layerHeight=480, visible=1),
                           drawable=dict(presentedTime=3.1, drawable=index + 1, reportedDrawable=index + 1, called=1)))
    gate = dict(occlusionVisible=1, windowVisible=1, hasScreen=1, appActive=1, keyWindow=1)
    return dict(os="macOS 15.0", gpu="Apple M2", provider="cpp", actualProvider="cpp", scenario=scenario, passed=True, stage="complete",
                error=None, diagnosticCloseError=None, debugDevice=True, deviceClass="MTLDebugDevice",
                loadedNative=IMAGE, frames=frames, close=[] if resize else events,
                settles=[dict(phase=phase, visibilityGateSample=gate) for phase in phases[:1 if resize else 2]],
                backingTransition="no-display-with-a-different-backing-scale" if resize else None)


class ReceiptTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.rows = required_rows()
        self.runs = hosted(self.rows)
        self.identity = dict(source=SOURCE, package=PACKAGE, libraries={"osx-arm64": IMAGE}, manifest_sha256="f" * 64)

        def archive(name):
            job = self.runs["product"].evidence(next(r for r in self.rows if r.key == "product/" + name), SOURCE, BRANCH)
            item, = job["artifacts"].values()
            return dict(item, job=job["job"])

        self.identity["producer"] = dict(run=self.runs["product"].info["id"], attempt=1,
                                         repository=REPO, workflow="product-ci.yml", branch=BRANCH,
                                         package_archive=archive("package"), rid_artifacts={r: archive(r) for r in LIBRARIES})
        self.physical = dict(source=SOURCE, package=PACKAGE, observations={})
        for scenario in ("retina-resize", "in-flight-close"):
            self.record("cpp", scenario, cocoa(scenario))
            control = dict(cocoa(scenario), actualProvider="managed", provider="managed")
            if scenario == "in-flight-close":
                admitted, dispose, retired, _ = control["close"]
                drain = dict(outstanding=1, queueCompleted=1, drawable=5, serial=8, atDrainEnd=retired["drawable"])
                control["close"] = [admitted, dict(dispose, outcome="definitive"),
                                    dict(attempt="control-retirement", outcome="qualified", drain=drain)]
            self.record("managed", scenario, control)

    def record(self, provider, scenario, receipt):
        name = f"{provider}-{scenario}"
        path = self.root / f"{name}.json"
        path.write_text(json.dumps(receipt))
        self.physical["observations"][name] = dict(file=path.name, sha256=hashlib.sha256(path.read_bytes()).hexdigest())

    def finish(self):
        index = self.root / "index.json"
        index.write_text(json.dumps(self.physical))
        return collect(SOURCE, BRANCH, self.runs, lambda rows, evidence: (
            self.identity, {row.key: dict(device="fixture", driver="fixture") for row in rows}),
            Physical(index))

    def passed(self):
        result = self.finish()
        self.assertEqual("passed", result["outcome"], result["gaps"])
        self.assertEqual(set(result["required"]), set(result["rows"]))
        return result

    def refused(self, key, reason):
        result = self.finish()
        self.assertEqual("refused", result["outcome"])
        self.assertIn(reason, result["gaps"][key])

    def test_complete_and_missing_row(self):
        result = self.passed()
        self.assertIn("all/vulkan/candidate/render-10", result["required"])
        self.assertNotIn("all/vulkan/candidate/render-2", result["required"])
        self.assertIn("desktop-packed/window/win32-swiftshader", result["required"])
        self.assertNotIn(str(self.root), json.dumps(result))
        row = next(row for row in self.rows if row.key == "all/vulkan/candidate/render-10")
        run = self.runs[row.route]
        run.jobs = [job for job in run.jobs if job["name"] != row.job]
        self.refused(row.key, "MISSING_JOB")

    def test_run_and_job_boundaries(self):
        for reason in ("WRONG_TREE", "CANCELLED", "DIAGNOSTIC", "ARTIFACT_DIGEST", "WRONG_BRANCH"):
            with self.subTest(reason=reason):
                self.runs = hosted(self.rows)
                self.passed()
                row = next(row for row in self.rows if row.key == "vulkan-headless-windows/render-10")
                run = self.runs[row.route]
                job = next(job for job in run.jobs if job["name"] == row.job)
                if reason == "WRONG_TREE":
                    run.info["head_sha"] = "2" * 40
                elif reason == "WRONG_BRANCH":
                    run.info["head_branch"] = "other"
                elif reason == "CANCELLED":
                    job["conclusion"] = "cancelled"
                elif reason == "DIAGNOSTIC":
                    run.jobs.append(dict(job, name="Diagnose: full page heap / render-10"))
                else:
                    next(a for a in run.artifacts if a["name"] == row.artifacts[0])["digest"] = "sha256:bad"
                self.refused(row.key, reason)

    def test_matching_format_cannot_hide_a_substituted_product_archive(self):
        self.passed()
        self.identity["producer"]["rid_artifacts"]["win-x64"]["sha256"] = "9" * 64
        self.refused("hosted", "PRODUCER_ARTIFACT")

    def test_packed_cocoa_receipt_is_bound_to_the_staged_image(self):
        kit = runpy.run_path(str(SCRIPTS / "tests/packed-gpu-window.test.py"))
        fixture = kit["WindowReceiptTests"]()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        report, (_, session, images, version, abi, _, digest, log) = fixture.fixture("cocoa")
        row = next(r for r in self.rows if r.key == "desktop-packed/window/cocoa")
        folder = self.root / "cocoa/evidence"
        folder.mkdir(parents=True)
        manifest = dict(version=version, abi=abi)
        identity = dict(libraries={"osx-arm64": dict(sha256=digest)})
        (folder / "window.log").write_bytes(log.read_bytes())
        for file, record in (("window", report), ("feed", manifest),
                             ("window-profile", dict(profile="cocoa", session=session, vulkan=images)),
                             ("cell", dict(profile="cocoa", rid="osx-arm64", mode="jit", exit=0))):
            (folder / f"{file}.json").write_text(json.dumps(record))
        self.assertEqual(report["started"]["adapter"]["name"], cell(row, self.root, manifest, identity)["device"])
        identity["libraries"]["osx-arm64"]["sha256"] = "b" * 64
        with self.assertRaisesRegex(ValueError, "NATIVE_HASH"):
            cell(row, self.root, manifest, identity)

    def test_unprimed_measurement_or_unmatched_retirement_cannot_pass(self):
        self.passed()
        report = cocoa("in-flight-close")
        report["frames"][0]["drawable"]["presentedTime"] = 0
        self.record("cpp", "in-flight-close", report)
        self.refused("physical/cpp-in-flight-close", "VISIBLE_PRESENT")
        report = cocoa("in-flight-close")
        report["close"][2]["drawable"]["serial"] += 1
        self.record("cpp", "in-flight-close", report)
        self.refused("physical/cpp-in-flight-close", "DRAWABLE_IDENTITY")

    def test_repeat_exact_physical_observation_when_runtime_changes(self):
        self.passed()
        self.identity["libraries"]["osx-arm64"] = dict(IMAGE, sha256="9" * 64)
        self.refused("physical/cpp-retina-resize", "REPEAT")
        self.refused("physical/cpp-in-flight-close", "REPEAT")

    def test_physical_tree_package_and_raw_receipt_are_independently_pinned(self):
        for field in ("source", "package", "observations"):
            with self.subTest(field=field):
                self.passed()
                original = deepcopy(self.physical)
                if field == "observations":
                    self.physical[field]["cpp-retina-resize"]["sha256"] = "9" * 64
                else:
                    self.physical[field] = {}
                self.refused("physical/cpp-retina-resize", "REPEAT")
                self.physical = original

    def test_live_warp_delta_and_rounding_must_fit_the_windows_portability_budget(self):
        (self.root / "scene.vulkan-native.txt").write_text("0.1989 0 0\n" * 576)
        (self.root / "scene.direct3d11-native.txt").write_text("0 0 0\n" * 576)
        log = self.root / "warp.txt"
        log.write_text("scene worst=0.001\n")
        self.assertIn("scene", portability(self.root, [log], self.root))
        log.write_text("scene worst=0.0011\n")
        with self.assertRaisesRegex(ValueError, "WARP_PORTABILITY"):
            portability(self.root, [log], self.root)
        log.write_text("")
        with self.assertRaisesRegex(ValueError, "WARP_CENSUS"):
            portability(self.root, [log], self.root)

    def test_unexpected_error_beside_a_handled_injection(self):
        kit = runpy.run_path(str(SCRIPTS / "tests/vulkan-suite-evidence.test.py"))
        case = kit["ReceiptTests"]()
        case.setUp()
        self.addCleanup(case.doCleanups)
        case.trace[0]["layer_version"] = 1
        case.trace[3].update(driver_version=1, api_version=1)
        case.suite_instances = kit["lifetime"](4, mode=1, purpose=EXPECTED_VALIDATION_ERROR)
        case.pumps.append(kit["pump"](4, "On", purpose=EXPECTED_VALIDATION_ERROR, errors=1))
        report = case.receipt(scope="focused")
        report.update(SOURCE, native_sha256="digest", validation_mode="strict")
        (case.root / "discover.jsonl").rename(case.root / "discovery.jsonl")
        (case.root / "suite.json").write_text(json.dumps(report))
        args = (case.root, "candidate", "strict", "focused", SOURCE, "digest")
        self.assertEqual(1, vulkan(*args)["injected"])
        case.pumps[0]["Errors"] = 1
        case.write_observations(case.observations)
        with self.assertRaisesRegex(ValueError, "VALIDATION_ERRORS"):
            vulkan(*args)


if __name__ == "__main__":
    unittest.main()
