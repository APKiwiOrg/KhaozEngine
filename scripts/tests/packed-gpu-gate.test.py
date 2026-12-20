"""Gate 3 joins successful route evidence at one source and binary identity."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import runpy
import shutil
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
from packed_gpu_gate import collect, required_rows
from packed_gpu_gate_campaign import Campaign, KIT
from packed_gpu_refusals import refusal
from packed_gpu_gate_distribution import cell, showcase
from packed_gpu_gate_cells import cells, player, probes, write
from packed_gpu_assets import CellRefusal, LIBRARIES, read_json, sha256
from packed_gpu_gate_cocoa import observation
from packed_gpu_gate_physical import Physical
from packed_gpu_gate_suites import portability, vulkan
from vulkan_suite_lifecycle import EXPECTED_VALIDATION_ERROR

SOURCE = dict(commit="a" * 40, tree="b" * 40, native_inputs="c" * 40)
PACKAGE = dict(id="KhaozEngine.Native", version="1.0.0", sha256="d" * 64)
IMAGE = dict(sha256="e" * 64, abi=1, rid="osx-arm64")


class ReceiptTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        owner = unittest.TestCase()
        cls.addClassCleanup(owner.doCleanups)
        cls.campaign = Campaign(owner)
        cls.complete = cls.campaign.finish()

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.rows = required_rows()
        self.runs = deepcopy(self.campaign.runs)
        self.identity = dict(source=SOURCE, package=PACKAGE, libraries={"osx-arm64": IMAGE}, manifest_sha256="f" * 64)
        self.physical = dict(source=SOURCE, package=PACKAGE, observations={})
        for scenario in ("retina-resize", "in-flight-close"):
            for provider in ("cpp", "managed"):
                self.record(provider, scenario, observation(scenario, IMAGE, provider))

    def record(self, provider, scenario, receipt):
        name = f"{provider}-{scenario}"
        path = self.root / f"{name}.json"
        path.write_text(json.dumps(receipt))
        self.physical["observations"][name] = dict(file=path.name, sha256=hashlib.sha256(path.read_bytes()).hexdigest())

    def physical_results(self):
        index = write(self.root / "index.json", self.physical)
        return Physical(index).join(self.identity)

    def passed(self):
        results = self.physical_results()
        self.assertTrue(all(row["outcome"] != "refused" for row in results.values()), results)
        return {"rows": {"physical/" + name: row for name, row in results.items()}}

    def refused(self, key, reason):
        if key.startswith("physical/"):
            result = self.physical_results()[key.split("/")[1]]
            self.assertEqual("refused", result["outcome"])
            self.assertEqual(reason, result["reason"])
        else:
            result = self.campaign.finish(self.runs)
            self.assertEqual("refused", result["outcome"])
            self.assertEqual(reason, result["gaps"][key])

    def test_complete_and_missing_row(self):
        result = self.complete
        self.assertEqual("passed", result["outcome"], result["gaps"])
        self.assertEqual(set(result["required"]), set(result["rows"]))
        self.assertEqual(set(LIBRARIES), set(result["identity"]["libraries"]))
        for provider in ("candidate", "control"):
            for leg in ("all/metal", "all/vulkan", "vulkan-headless-windows", "vulkan-headless-linux-arm64"):
                self.assertGreater(result["counts"][leg + "/" + provider]["Passed"], 0)
        for leg in ("vulkan-headless-windows", "vulkan-headless-linux-arm64"):
            differential = result["rows"][leg + "/render-10"]
            self.assertTrue(differential["matched_failures"])
            self.assertTrue(differential["approved_provider_skips"])
        self.assertEqual("passed", result["rows"]["desktop-packed/goldens"]["counts"]["verdict"])
        self.assertTrue(result["rows"]["desktop-packed/showcase"]["player_sha256"])
        self.assertIn("desktop-packed/refusals/d3d11-only", result["required"])
        self.assertIn("all/vulkan/candidate/render-10", result["required"])
        self.assertNotIn("all/vulkan/candidate/render-2", result["required"])
        self.assertIn("desktop-packed/window/win32-swiftshader", result["required"])
        self.assertNotIn(str(self.campaign.root), json.dumps(result))
        row = next(row for row in self.rows if row.key == "all/vulkan/candidate/render-10")
        run = self.runs[row.route]
        run.jobs = [job for job in run.jobs if job["name"] != row.job]
        self.refused(row.key, "MISSING_JOB")

    def test_successful_jobs_do_not_replace_a_missing_windows_verdict(self):
        self.assertEqual("passed", self.complete["outcome"])
        campaign = self.campaign
        name = "windows-packed-vulkan-goldens"
        item = next(entry for entry in campaign.runs["desktop-packed"].artifacts if entry["name"] == name)
        original = campaign.downloads[item["id"]], item["digest"]
        directory = self.root / "outputs"
        shutil.copytree(campaign.root / "desktop-packed" / name, directory)
        (directory / "packed-goldens.json").unlink()
        path = self.root / "missing.zip"
        KIT["directory_archive"](directory, path)
        campaign.downloads[item["id"]], item["digest"] = path, "sha256:" + sha256(path)
        try:
            result = campaign.finish()
        finally:
            campaign.downloads[item["id"]], item["digest"] = original
        self.assertEqual("refused", result["outcome"])
        self.assertEqual("REQUIRED_FILE", result["gaps"]["desktop-packed/goldens"])
        self.assertEqual("packed-goldens.json", result["details"]["desktop-packed/goldens"]["file"])

    def test_job_labels_without_four_library_identities_cannot_qualify(self):
        self.assertEqual("passed", self.complete["outcome"])
        identity = deepcopy(self.complete["identity"])
        del identity["libraries"]["win-x64"]
        result = collect(self.campaign.source, self.campaign.branch, self.runs,
                         lambda rows, evidence: (identity, self.complete["rows"]), Physical(self.campaign.index))
        self.assertEqual("GATE_LIBRARIES", result["gaps"]["hosted"])

    def test_each_packed_refusal_and_the_same_session_warp_control_are_required(self):
        for name, file, field, value, reason in (
                ("missing-loader", "missing-loader", "missingLoader", False, "PROBE_LOADER"),
                ("missing-driver", "missing-driver", "missingDriver", False, "PROBE_DRIVER"),
                ("unsupported-device", "unsupported-device", "session", "another", "PROBE_SESSION"),
                ("unsupported-rid", "unsupported-rid", "rid", "linux-x64", "PROBE_SESSION"),
                ("d3d11-only", "d3d11-only", "manifest", "c"*64, "PROBE_SESSION"),
                ("d3d11-only", "warp", "session", "another", "PROBE_SESSION"),
                ("d3d11-only", "warp", "process", 2, "WARP_CONTROL")):
            with self.subTest(name=name, file=file, field=field):
                self.assertIn("desktop-packed/refusals/" + name, self.complete["rows"])
                rid = "win-x64" if name == "d3d11-only" else "linux-x64"
                identity = self.campaign.identity
                probes(self.root, rid, identity)
                self.assertTrue(refusal(self.root, name, identity)["refusal"])
                path = self.root / (file + ".json")
                report = read_json(path)
                path.unlink()
                with self.assertRaises(CellRefusal) as absent:
                    refusal(self.root, name, identity)
                self.assertEqual("MISSING_PROBE", absent.exception.reason)
                write(path, report | {field:value})
                session = read_json(self.root / "session.json")
                session["processes"][file]["sha256"] = sha256(path)
                write(self.root / "session.json", session)
                with self.assertRaises(CellRefusal) as changed:
                    refusal(self.root, name, identity)
                self.assertEqual(reason, changed.exception.reason)

    def test_linux_smokes_need_both_runtime_steps(self):
        for rid in ("linux-x64", "linux-arm64"):
            for state in ("missing", "skipped"):
                with self.subTest(rid=rid, state=state):
                    self.runs = deepcopy(self.campaign.runs)
                    job = next(j for j in self.runs["product"].jobs if j["name"] == f"Test: native-smoke-{rid}")
                    step = "Test: native package JIT on headless Linux SDK"
                    job["steps"] = [s for s in job["steps"] if s["name"] != step]
                    job["steps"].append(dict(name=step, status="completed", conclusion="success"))
                    self.assertIn("product/smoke/"+rid, self.complete["rows"])
                    if state == "missing":
                        job["steps"].pop()
                    else:
                        job["steps"][-1]["conclusion"] = state
                    self.refused("product/smoke/" + rid, "MISSING_STEP")

    def test_close_requires_live_pending_and_matched_retired_drawables(self):
        for provider, mutations in (
                ("cpp", [((1, "drawable", "completed"), 1), ((2, "host", "layerAttached"), 0),
                         ((1, "host", "visible"), 1), ((0, "drawable", "called"), 1),
                         ((2, "drawable", "reportedDrawable"), 4), ((3, "host", "closeStarted"), 0)]),
                ("managed", [((1, "host", "visible"), 1), ((1, "host", "layerAttached"), 0),
                             ((2, "drain", "before", "viewLive"), 0), ((2, "drain", "after", "closeStarted"), 1),
                             ((2, "drain", "atDrainEnd", "alive"), 0)])):
            key = "physical/" + provider + "-in-flight-close"
            control = observation("in-flight-close", IMAGE, provider, deferred=provider == "managed")
            self.record(provider, "in-flight-close", control)
            row = self.passed()["rows"][key]
            self.assertEqual("unqualified" if provider == "managed" else "passed", row["outcome"])
            for path, value in mutations:
                with self.subTest(provider=provider, path=path):
                    changed = deepcopy(control)
                    target = changed["close"]
                    for part in path[:-1]:
                        target = target[part]
                    target[path[-1]] = value
                    self.record(provider, "in-flight-close", changed)
                    code = (("CLOSE_ADMISSION", "CLOSE_PENDING", "CLOSE_RETIREMENT", "CLOSE_RETRY")[path[0]]
                            if provider == "cpp" else "CONTROL_DISPOSAL" if path[0] == 1
                            else "CONTROL_CALLBACK" if path[2] == "atDrainEnd" else "CONTROL_DRAIN")
                    self.refused(key, code)
            self.record(provider, "in-flight-close", control)

    def test_physical_capture_and_backing_transition_are_measured(self):
        key = "physical/cpp-retina-resize"
        for moved in (False, True):
            control = observation("retina-resize", IMAGE, moved=moved)
            self.record("cpp", "retina-resize", control)
            self.assertEqual(not moved, "gap" in self.passed()["rows"][key])
            for reason, change in (
                    ("COCOA_CAPTURE", lambda r: r["frames"][1].pop("capture")),
                    ("COCOA_CAPTURE", lambda r: r["frames"][1]["capture"].update(digest="a" * 64)),
                    ("COCOA_PHASES", lambda r: r.update(backingTransition="unknown")),
                    ("COCOA_PHASES", lambda r: r.update(backingTransition=
                        "no-display-with-a-different-backing-scale" if moved else "observed")),
                    ("COCOA_ADVANCE", lambda r: r["frames"][-1].update(candidateFrameSequence=2)),
                    ("COCOA_EXTENT", lambda r: r["frames"][-1]["host"].update(pointWidth=128)),
                    ("COCOA_EXTENT", lambda r: r["frames"][-1]["host"].update(scale=3))):
                with self.subTest(reason=reason, moved=moved):
                    changed = deepcopy(control)
                    change(changed)
                    self.record("cpp", "retina-resize", changed)
                    self.refused(key, reason)

    def test_run_and_job_boundaries(self):
        for reason in ("WRONG_TREE", "CANCELLED", "DIAGNOSTIC", "ARTIFACT_DIGEST", "WRONG_BRANCH"):
            with self.subTest(reason=reason):
                self.runs = deepcopy(self.campaign.runs)
                row = next(row for row in self.rows if row.key == "vulkan-headless-windows/render-10")
                self.assertIn(row.key, self.complete["rows"])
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
        self.assertEqual("passed", self.complete["outcome"])
        for key in ("linux-x64", "win-x64", "package"):
            with self.subTest(key=key):
                runs = deepcopy(self.campaign.runs)
                name = "khaoz-native-package" if key == "package" else "khaoz-native-stage-" + key
                next(a for a in runs["product"].artifacts if a["name"] == name)["digest"] = "sha256:" + "9"*64
                result = self.campaign.finish(runs)
                self.assertEqual("PRODUCER_ARTIFACT", result["gaps"]["product/"+key])

    def test_packed_headless_validation_tier_is_measured(self):
        rid = "linux-x64"
        row = next(row for row in self.rows if row.key == "desktop-packed/linux-x64/jit")
        identity = dict(abi=29, package=dict(version="25.0.0"), libraries={rid:dict(sha256="e"*64)})
        manifest = dict(abi=29, version="25.0.0")
        cells(self, self.root, manifest, identity, rid)
        directory = self.root / "gpu-packed-linux-x64"
        receipt = directory / "jit/evidence/headless.json"
        cell(row, directory, manifest, identity)
        for field in ("observedMode", "requestedMode"):
            with self.subTest(field=field):
                report = read_json(receipt)
                report["started"]["validation"][field] = "Strict"
                write(receipt, report)
                with self.assertRaises(CellRefusal) as failure:
                    cell(row, directory, manifest, identity)
                self.assertEqual("VALIDATION_MODE", failure.exception.reason)
                report["started"]["validation"][field] = "On"
                write(receipt, report)
        self.assertEqual("On", row.tier)
        for rid in ("linux-x64", "linux-arm64", "win-x64"):
            for mode in ("jit", "aot"):
                packed = self.complete["rows"][f"desktop-packed/{rid}/{mode}"]
                self.assertEqual(("On", "On", "On"),
                                 (packed["tier"], packed["requested_mode"], packed["observed_mode"]))
        self.assertEqual("sync", next(r.tier for r in self.rows if r.key == "product/vulkan"))

    def test_showcase_replays_presentation_and_checks_the_entire_raw_receipt(self):
        for name in ("native.nupkg", "khaoz_native.dll", "inventory.json"):
            (self.root / name).write_bytes(name.encode())
        write(self.root / "manifest.json", dict(inventory_sha256=sha256(self.root / "inventory.json")))
        identity, receipt = player(self, self.root, self.root, self.root / "khaoz_native.dll",
                                   "native.nupkg", "25.0.0", 29, SOURCE)
        root = self.root
        class Local:
            def get(self, route, name):
                return root / name
        showcase(Local(), identity)
        original = read_json(receipt)
        for change, reason in (("fault", "WINDOW_PRESENT"), ("raw", "SHOWCASE_RECEIPT_HASH")):
            with self.subTest(change=change):
                report = deepcopy(original)
                if change == "fault":
                    report["captures"][0]["observed"]["driverResult"] = -4
                else:
                    report["worldFrames"] += 1
                write(receipt, report)
                with self.assertRaises(CellRefusal) as failure:
                    showcase(Local(), identity)
                self.assertEqual(reason, failure.exception.reason)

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
        with self.assertRaises(CellRefusal) as caught:
            cell(row, self.root, manifest, identity)
        self.assertEqual("NATIVE_HASH", caught.exception.reason)

    def test_unprimed_measurement_or_unmatched_retirement_cannot_pass(self):
        self.passed()
        report = observation("in-flight-close", IMAGE)
        report["frames"][0]["drawable"]["presentedTime"] = 0
        self.record("cpp", "in-flight-close", report)
        self.refused("physical/cpp-in-flight-close", "VISIBLE_PRESENT")
        report = observation("in-flight-close", IMAGE)
        report["close"][2]["drawable"]["serial"] += 1
        self.record("cpp", "in-flight-close", report)
        self.refused("physical/cpp-in-flight-close", "DRAWABLE_IDENTITY")

    def test_repeat_exact_physical_observation_when_runtime_changes(self):
        self.passed()
        self.identity["libraries"]["osx-arm64"] = dict(IMAGE, sha256="9" * 64)
        self.refused("physical/cpp-retina-resize", "BINARY_IDENTITY")
        self.refused("physical/cpp-in-flight-close", "BINARY_IDENTITY")

    def test_physical_tree_package_and_raw_receipt_are_independently_pinned(self):
        for field in ("source", "package", "observations"):
            with self.subTest(field=field):
                self.passed()
                original = deepcopy(self.physical)
                if field == "observations":
                    self.physical[field]["cpp-retina-resize"]["sha256"] = "9" * 64
                else:
                    self.physical[field] = {}
                self.refused("physical/cpp-retina-resize", "RECEIPT_DIGEST" if field == "observations" else "TREE_OR_PACKAGE")
                self.physical = original

    def test_live_warp_delta_and_rounding_must_fit_the_windows_portability_budget(self):
        (self.root / "scene.vulkan-native.txt").write_text("0.1989 0 0\n" * 576)
        (self.root / "scene.direct3d11-native.txt").write_text("0 0 0\n" * 576)
        log = self.root / "warp.txt"
        log.write_text("scene worst=0.001\n")
        self.assertIn("scene", portability(self.root, [log], self.root))
        log.write_text("scene worst=0.0011\n")
        with self.assertRaises(CellRefusal) as caught:
            portability(self.root, [log], self.root)
        self.assertEqual("WARP_PORTABILITY", caught.exception.reason)
        log.write_text("")
        with self.assertRaises(CellRefusal) as caught:
            portability(self.root, [log], self.root)
        self.assertEqual("WARP_CENSUS", caught.exception.reason)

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
        with self.assertRaises(CellRefusal) as caught:
            vulkan(*args)
        self.assertEqual("SUITE", caught.exception.reason)
        self.assertIn("VALIDATION_ERRORS", caught.exception.identifiers["problems"])


if __name__ == "__main__":
    unittest.main()
