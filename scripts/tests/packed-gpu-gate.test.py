"""Gate 3 joins successful route evidence at one source and binary identity."""

from copy import deepcopy
import hashlib
import importlib
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(SCRIPTS), str(SCRIPTS.parent / "native/probes/window-system")]
import packed_gpu_gate
from packed_gpu_gate import collect, required_rows
from packed_gpu_gate_campaign import Campaign, KIT
import packed_gpu_gate_samples as samples
from packed_gpu_refusals import refusal
from packed_gpu_gate_distribution import cell, minimum, showcase, stage_proof, vulkan_pair
from packed_gpu_gate_host import RESOLVER, pages as pages_of_run
from packed_gpu_gate_cells import cells, opened, player, probes, write
from packed_gpu_assets import CellRefusal, LIBRARIES, read_json, sha256
from packed_gpu_gate_cocoa import callback, observation
from packed_gpu_gate_physical import COCOA, Physical, cocoa_captures
from packed_gpu_gate_suites import metal, portability, vulkan
import packed_gpu_window
from native_stage import StageRefusal, abi_version
from test_compare_receipts import on_profile, receipt as vulkan_receipt, run_record
from vulkan_suite_lifecycle import EXPECTED_VALIDATION_ERROR

PROBE = importlib.import_module("run-managed")
STOCK_AND_OTHER = (("silk", "sdl"), ("sdl", "silk"))
SOURCE = dict(commit="a" * 40, tree="b" * 40, native_inputs="c" * 40)
PACKAGE = dict(id="KhaozEngine.Native", version="1.0.0", sha256="d" * 64)
IMAGE = dict(sha256="e" * 64, abi=1, rid="osx-arm64")


def remembered(function):
    proofs = {}

    def proof(subject, *rest):
        key = getattr(subject, "key", None) or rest[0]
        if key not in proofs:
            proofs[key] = function(subject, *rest)
        return deepcopy(proofs[key])
    return proof


class ReceiptTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        owner = unittest.TestCase()
        cls.addClassCleanup(owner.doCleanups)
        cls.campaign = Campaign(owner)
        # A replay changes the packed route alone, so the other routes keep the proofs of the complete run.
        cls.other_routes = {name: remembered(getattr(packed_gpu_gate, name))
                            for name in ("matrix", "stock_metal", "product_gpu", "headless")}
        with patch.multiple(packed_gpu_gate, **cls.other_routes):
            cls.complete = cls.campaign.finish()

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.rows = required_rows()
        self.runs = deepcopy(self.campaign.runs)
        self.identity = dict(source=SOURCE, package=PACKAGE, libraries={"osx-arm64": IMAGE}, manifest_sha256="f" * 64)
        self.physical = dict(source=SOURCE, package=PACKAGE, observations={})
        self.record_captures()

    def record_captures(self):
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
        self.assertGreater(result["counts"]["all/windows-vulkan/candidate"]["Passed"], 0)
        allocation = "KhaozEngine.Tests.Gpu.MotionFrameAllocationGpuTests"
        for leg, shard in (("all/vulkan/candidate", "render-8"), ("all/windows-vulkan/candidate", "render-9")):
            self.assertEqual([f"{leg}/{shard}"], [key for key, row in result["rows"].items() if key.startswith(leg + "/")
                                                  and any(allocation in item["method"] for item in row.get("theories", []))])
        upload = ("KhaozEngine.Tests.Gpu.StreamedUploadBlocksGpuTests."
                  "ASteadyStreamedFrameStaysInsideItsUploadAllocationBudget")
        for leg, upload_shard in (("vulkan-headless-windows", "render-10"),
                                  ("vulkan-headless-linux-arm64", "render-9")):
            differential = result["rows"][leg + "/render-10"]
            self.assertTrue(differential["matched_failures"])
            skipped = result["rows"][f"{leg}/{upload_shard}"]["approved_provider_skips"]
            self.assertEqual([("control", upload)] * 2, [(row["provider"], row["case"][1]) for row in skipped])
            if upload_shard != "render-10":
                self.assertEqual([], differential["approved_provider_skips"])
        self.assertEqual("passed", result["rows"]["desktop-packed/goldens"]["counts"]["verdict"])
        self.assertTrue(result["rows"]["desktop-packed/showcase"]["player_sha256"])
        required = samples.REQUIRED["REQUIRED"]
        for api in ("vulkan", "windows-vulkan", "metal"):
            receipts = [row["required_results"] for key, row in result["rows"].items()
                        if key.startswith(f"all/{api}/native-renderer/") and not key.endswith("/summary")]
            self.assertEqual(len(required[f"{api}-native-renderer"]), sum(sum(cases.values()) for cases in receipts))
        stock = result["rows"]["metal-native/render-2"]
        self.assertGreater(stock["counts"]["passed"], 0)
        self.assertEqual(result["rows"]["all/metal/candidate/render-2"]["candidate_window_contracts"],
                         stock["candidate_window_contracts"])
        self.assertIn("desktop-packed/refusals/d3d11-only", result["required"])
        self.assertIn("all/vulkan/candidate/render-10", result["required"])
        self.assertNotIn("all/vulkan/candidate/render-2", result["required"])
        self.assertIn("desktop-packed/window/win32-swiftshader", result["required"])
        for rid in ("linux-x64", "linux-arm64", "osx-arm64", "win-x64"):
            self.assertIn(f"product/managed/{rid}", result["required"])
        self.assertNotIn(str(self.campaign.root), json.dumps(result))
        row = next(row for row in self.rows if row.key == "all/vulkan/candidate/render-10")
        run = self.runs[row.route]
        run.jobs = [job for job in run.jobs if job["name"] != row.job]
        self.refused(row.key, "MISSING_JOB")

    def replay_archive(self, name, change):
        campaign = self.campaign
        item = next(entry for entry in self.runs["desktop-packed"].artifacts if entry["name"] == name)
        with tempfile.TemporaryDirectory(dir=self.root) as work, patch.dict(campaign.downloads):
            directory = Path(work) / "outputs"
            shutil.copytree(campaign.root / "desktop-packed" / name, directory)
            change(directory)
            path = Path(work) / "updated.zip"
            KIT["directory_archive"](directory, path)
            campaign.downloads[item["id"]] = path
            item["digest"] = "sha256:" + sha256(path)
            with patch.multiple(packed_gpu_gate, **self.other_routes):
                return campaign.finish(self.runs)

    def test_gate_three_requires_fresh_objects_in_each_stage_record(self):
        campaign = self.campaign
        identity = dict(campaign.identity, producer=campaign.producer)
        folder = campaign.root
        mac_stage = folder / "metal-packed-macos-15" / "metal-packed-macos-15"
        profile = "linux-arm64-x11"
        wsi = folder / "vulkan-window-system-probe" / "vulkan-wsi-linux-arm64"
        row = next(row for row in self.rows if row.route == "vulkan-window-system-probe" and row.name == profile)
        native_package = next(item for item in read_json(campaign.feed_dir / "manifest.json")["packages"]
                              if item["id"] == "KhaozEngine.Native")
        sizes = dict(package=native_package, entries={"THIRD-PARTY-NOTICES.txt": {
            "sha256": sha256(mac_stage / "THIRD-PARTY-NOTICES.txt")}})
        cases = [
            ("osx-arm64", folder / "all" / "metal-suite-native-osx-arm64", "qualification.json",
             lambda directory: stage_proof(directory, identity, "osx-arm64")),
            ("linux-arm64", folder / "vulkan-headless-linux-arm64" / "vulkan-headless-native-linux-arm64",
             "qualification.json", lambda directory: stage_proof(directory, identity, "linux-arm64")),
            ("win-x64", folder / "vulkan-headless-windows" / "vulkan-headless-native-win-x64",
             "qualification.json", lambda directory: stage_proof(directory, identity, "win-x64")),
            ("win-x64", folder / "desktop-packed" / "vulkan-headless-native-win-x64",
             "qualification.json", lambda directory: stage_proof(directory, identity, "win-x64")),
            ("osx-arm64", mac_stage, "qualification.json", lambda directory: minimum(
                SimpleNamespace(get=lambda *_: directory), identity, sizes)),
            ("linux-arm64", wsi, "profile-stage.json", lambda directory: vulkan_pair(row, directory, identity)),
        ]
        for index, (rid, original, name, validate) in enumerate(cases):
            with self.subTest(archive=original.relative_to(folder)):
                validate(original)
                directory = self.root / str(index)
                shutil.copytree(original, directory)
                path = directory / name
                stage = dict(read_json(path), reused_objects=2)
                for count in (2, None):
                    with self.subTest(count=count):
                        if count is None:
                            stage.pop("reused_objects")
                        write(path, stage)
                        if name == "profile-stage.json":
                            expected = directory / f"profile-{profile}-expected.json"
                            write(expected, dict(read_json(expected), stage=stage))
                        with self.assertRaises(StageRefusal) as caught:
                            validate(directory)
                        self.assertEqual("KHAOZ_STAGE_REUSED_OBJECTS", caught.exception.reason)
                        self.assertEqual({"rid": rid, "actual": count}, caught.exception.identifiers)

    def test_gate_three_requires_fresh_objects_in_metal_candidate_receipts(self):
        row = next(row for row in self.rows if row.key == "all/metal/candidate/rest")
        stage = self.campaign.stage("osx-arm64")
        directory = self.root / "metal"
        shutil.copytree(self.campaign.root / "all" / "metal-suite-candidate-rest", directory)
        receipt = directory / "metal-suite.json"
        report = read_json(receipt)
        metal(directory, row, "rest", stage)
        for count in (2, None):
            with self.subTest(count=count):
                report["native"]["reused_objects"] = count
                if count is None:
                    del report["native"]["reused_objects"]
                write(receipt, report)
                with self.assertRaises(StageRefusal) as caught:
                    metal(directory, row, "rest", stage)
                self.assertEqual("KHAOZ_STAGE_REUSED_OBJECTS", caught.exception.reason)
                self.assertEqual({"rid": "osx-arm64", "actual": count}, caught.exception.identifiers)

    def test_gate_three_requires_fresh_objects_in_the_packed_golden_stage_copy(self):
        for count in (2, None):
            with self.subTest(count=count):
                def change(directory):
                    path = directory / "stage.json"
                    record = dict(read_json(path), reused_objects=count)
                    if count is None:
                        del record["reused_objects"]
                    write(path, record)

                result = self.replay_archive("windows-packed-vulkan-inputs", change)
                self.assertEqual("refused", result["outcome"])
                self.assertEqual("KHAOZ_STAGE_REUSED_OBJECTS", result["gaps"]["desktop-packed/goldens"])

    def test_an_inventory_with_a_repeated_row_or_a_falling_count_is_refused(self):
        rows = [dict(id=number) for number in range(102)]
        for case, pages, complete in (
                ("two pages", [(102, rows[:100]), (102, rows[100:])], True),
                ("repeated row", [(101, rows[:100]), (101, rows[99:100])], False),
                ("falling count", [(102, rows[:100]), (101, rows[100:101])], False)):
            with self.subTest(case=case), patch.dict(RESOLVER, github_object=lambda endpoint: dict(
                    zip(("total_count", "jobs"), pages[int(endpoint.rpartition("=")[2]) - 1]))):
                if complete:
                    self.assertEqual(rows, pages_of_run("runs/7", "jobs"))
                else:
                    with self.assertRaises(ValueError):
                        pages_of_run("runs/7", "jobs")

    def test_successful_jobs_do_not_replace_a_missing_windows_verdict(self):
        self.assertEqual("passed", self.complete["outcome"])
        result = self.replay_archive("windows-packed-vulkan-goldens",
                                     lambda d: (d / "packed-goldens.json").unlink())
        self.assertEqual("refused", result["outcome"])
        self.assertEqual("REQUIRED_FILE", result["gaps"]["desktop-packed/goldens"])
        self.assertEqual("packed-goldens.json", result["details"]["desktop-packed/goldens"]["file"])

    def test_showcase_needs_sync_even_after_rehashing_the_raw_receipt_and_archive(self):
        key = "desktop-packed/showcase"
        control = self.complete["rows"][key]
        self.assertEqual("sync", control["tier"])
        for mutation in ("on", "missing"):
            def change(directory):
                path = directory / "showcase.json"
                raw = read_json(path)
                validation = raw["startup"]["started"]["validation"]
                self.assertTrue(validation["apiArmed"])
                if mutation == "on":
                    validation.update(requestedMode="On", observedMode="On")
                else:
                    del validation["observedMode"]
                witness = directory / "hosted.json"
                write(witness, dict(read_json(witness), receiptSha256=sha256(write(path, raw))))

            with self.subTest(mutation=mutation):
                result = self.replay_archive("showcase-packed-win-x64-evidence", change)
                self.assertEqual("refused", result["outcome"])
                self.assertEqual("VALIDATION_MODE", result["gaps"][key])
        self.assertEqual(("Sync", "Sync"), (control["requested_mode"], control["observed_mode"]))

    def test_linux_refusals_need_distinct_host_processes_but_allow_a_container_pid_collision(self):
        def collide(directory, name):
            copy = read_json(directory / "missing-loader.json")["process"]
            path = directory / (name + ".json")
            session = read_json(directory / "session.json")
            session["processes"][name]["sha256"] = sha256(write(path, dict(read_json(path), process=copy)))
            write(directory / "session.json", session)

        key = "desktop-packed/refusals/missing-driver"
        self.assertIn(key, self.complete["rows"])
        probes(self.root, "linux-x64", self.campaign.identity)
        collide(self.root, "unsupported-rid")
        self.assertEqual("UnsupportedRid", refusal(self.root, "unsupported-rid", self.campaign.identity)["cause"])
        self.assertEqual("DriverMissing", refusal(self.root, "missing-driver", self.campaign.identity)["refusal"])
        result = self.replay_archive("gpu-packed-refusals-linux-x64", lambda d: collide(d, "missing-driver"))
        self.assertEqual("refused", result["outcome"])
        self.assertEqual("PROBE_PROCESS_REUSED", result["gaps"][key])

    def test_a_missing_driver_and_a_too_old_one_keep_their_own_reasons(self):
        adapters = dict(family="VulkanBackendCreationStateException", candidateCount=1, candidateNames=["GPU"],
                        candidateRejections=["old"])
        for scenario, changes, reason in (
                ("missing-loader", dict(reason="MachineUnsupported"), "PROBE_REQUIREMENT"),
                ("missing-driver", dict(reason="DriverTooOld"), "PROBE_REQUIREMENT"),
                ("missing-driver-window", dict(reason="WindowInstanceExtensionMissing"), "PROBE_REQUIREMENT"),
                ("unsupported-device", dict(reason="DriverTooOld"), "PROBE_ADAPTERS"),
                ("d3d11-only", adapters | dict(reason="DriverTooOld"), None),
                ("d3d11-only", dict(family=adapters["family"], reason="DriverMissing", physicalDeviceCount=0), None),
                ("d3d11-only", dict(family=adapters["family"], reason="DriverMissing", physicalDeviceCount=1), "PROBE_COUNT")):
            with self.subTest(scenario=scenario, changes=changes):
                probes(self.root, "win-x64" if scenario == "d3d11-only" else "linux-x64", self.campaign.identity)
                path, session = self.root / f"{scenario}.json", read_json(self.root / "session.json")
                report = read_json(path)
                report["report"]["refusal"].update(changes)
                session["processes"][scenario]["sha256"] = sha256(write(path, report))
                write(self.root / "session.json", session)
                try:
                    actual = refusal(self.root, scenario, self.campaign.identity)["refusal"]
                except CellRefusal as error:
                    actual = error.reason
                self.assertEqual(reason or changes["reason"], actual)

    def test_missing_presentation_refusal_cannot_be_replaced_by_a_green_window_job(self):
        key = "desktop-packed/refusals/presentation-refused"
        self.assertEqual("passed", self.complete["outcome"])
        result = self.replay_archive("gpu-packed-refusals-linux-x64", lambda d: (d / "presentation-refused.json").unlink())
        self.assertEqual("refused", result["outcome"])
        self.assertEqual("MISSING_PROBE", result["gaps"][key])
        self.assertEqual("WindowPresentQueueMissing", self.complete["rows"][key]["refusal"])

    def replay_presentation_probe(self, scenario, mutate):
        def change(directory):
            path = directory / (scenario + ".json")
            raw = read_json(path)
            mutate(raw["report"])
            session = read_json(directory / "session.json")
            session["processes"][scenario]["sha256"] = sha256(write(path, raw))
            write(directory / "session.json", session)

        return self.replay_archive("gpu-packed-refusals-linux-x64", change)

    def test_presentation_headless_control_requires_clean_unarmed_off_validation(self):
        key = "desktop-packed/refusals/presentation-refused"
        self.assertEqual("passed", self.complete["outcome"])
        self.assertEqual("WindowPresentQueueMissing", self.complete["rows"][key]["refusal"])
        for field, value, reason in (
                ("validation", None, "VALIDATION_PROFILE"),
                ("observedMode", "On", "VALIDATION_MODE"),
                ("errorCount", 1, "VALIDATION_ERRORS")):
            def mutate(report):
                started = report["started"]
                if field == "validation":
                    del started["validation"]
                else:
                    started["validation"][field] = value

            with self.subTest(field=field):
                result = self.replay_presentation_probe("presentation-headless", mutate)
                self.assertEqual("refused", result["outcome"])
                self.assertEqual(reason, result["gaps"][key])

    def test_presentation_rejection_identifies_every_candidate(self):
        key = "desktop-packed/refusals/presentation-refused"
        self.assertEqual("passed", self.complete["outcome"])
        self.assertEqual("WindowPresentQueueMissing", self.complete["rows"][key]["refusal"])
        for field, value in (("candidateRejections", [" \t "]), ("candidateRejections", "x"),
                             ("candidateCount", True)):
            with self.subTest(field=field, value=value):
                result = self.replay_presentation_probe("presentation-refused",
                    lambda report: report["refusal"].update({field: value}))
                self.assertEqual("refused", result["outcome"])
                self.assertEqual("PRESENTATION_REFUSAL", result["gaps"][key])

    def test_presentation_details_cover_other_rejected_adapters(self):
        identity = self.campaign.identity
        probes(self.root, "linux-x64", identity)
        scenario = "presentation-refused"
        path = self.root / (scenario + ".json")
        raw = read_json(path)
        raw["report"]["refusal"].update(candidateCount=2, candidateNames=["other", "llvmpipe"],
            candidateRejections=["missing capability", "no present queue"],
            candidateWindowRefusals=[None, "WindowPresentQueueMissing"])
        session = read_json(self.root / "session.json")

        def check(record):
            session["processes"][scenario]["sha256"] = sha256(write(path, record))
            write(self.root / "session.json", session)
            return refusal(self.root, scenario, identity)

        self.assertEqual(["other", "llvmpipe"], check(raw)["rejected"])
        for field, value in (("candidateNames", "  "), ("candidateNames", 1),
                             ("candidateRejections", None), ("candidateRejections", " "),
                             ("candidateWindowRefusals", False), ("candidateWindowRefusals", " "),
                             ("candidateWindowRefusals", "WindowSwapchainExtensionMissing"),
                             ("candidateWindowRefusals", "UnknownWindowReason")):
            with self.subTest(field=field, value=value):
                changed = deepcopy(raw)
                changed["report"]["refusal"][field][0] = value
                with self.assertRaises(CellRefusal) as failure:
                    check(changed)
                self.assertEqual("PRESENTATION_REFUSAL", failure.exception.reason)

    def test_presentation_refusal_requires_the_same_headless_adapter_and_session(self):
        identity = self.campaign.identity
        probes(self.root, "linux-x64", identity)
        scenario = "presentation-refused"
        result = refusal(self.root, scenario, identity)
        self.assertEqual("WindowPresentQueueMissing", result["refusal"])
        self.assertEqual([result["device"]], result["rejected"])
        self.assertNotEqual(result["headless_process"], result["process"])
        session = read_json(self.root / "session.json")
        for name, fields, value, reason in (
                ("presentation-headless", None, None, "MISSING_PROBE"),
                ("presentation-headless", ("session",), "other", "PROBE_SESSION"),
                ("presentation-headless", ("manifest",), "d" * 64, "PROBE_SESSION"),
                ("presentation-headless", ("image", "sha256"), "d" * 64, "PROBE_RUNTIME"),
                ("presentation-headless", ("presentation", "driverSha256"), "a" * 64, "PRESENTATION_PROFILE"),
                ("presentation-headless", ("report", "started", "adapter", "name"), "other", "PRESENTATION_REFUSAL"),
                ("presentation-headless", ("report", "started", "selectionSource"), "FallbackAfterFailure", "PRESENTATION_REFUSAL"),
                ("presentation-headless", ("report", "started", "provider", "type"), "other", "WRONG_PROVIDER"),
                ("presentation-headless", ("report", "started", "validation", "requestedMode"), "On", "VALIDATION_MODE"),
                ("presentation-headless", ("report", "started", "validation", "apiRequested"), True, "VALIDATION_PROFILE"),
                ("presentation-headless", ("report", "started", "validation", "apiArmed"), True, "VALIDATION_PROFILE"),
                ("presentation-headless", ("report", "started", "validation", "errorCount"), False, "VALIDATION_ERRORS"),
                ("presentation-headless", ("report", "started", "validation", "errorCount"), 0.0, "VALIDATION_ERRORS"),
                (scenario, ("process",), result["headless_process"], "PROBE_PROCESS_REUSED"),
                (scenario, ("presentation", "display"), ":77", "PRESENTATION_PROFILE"),
                (scenario, ("report", "started"), {}, "PROBE_OUTCOME"),
                (scenario, ("report", "refusal", "windowKind"), "Win32", "PRESENTATION_REFUSAL"),
                (scenario, ("report", "refusal", "family"), "other", "PRESENTATION_REFUSAL"),
                (scenario, ("report", "refusal", "reason"), "EligibleDeviceMissing", "PRESENTATION_REFUSAL"),
                (scenario, ("report", "refusal", "requiredExtension"), "VK_KHR_swapchain", "PRESENTATION_REFUSAL"),
                (scenario, ("report", "refusal", "candidateRejections"), [], "PRESENTATION_REFUSAL"),
                (scenario, ("report", "refusal", "candidateWindowRefusals"), [None], "PRESENTATION_REFUSAL")):
            with self.subTest(name=name, fields=fields):
                probes(self.root, "linux-x64", identity)
                path = self.root / (name + ".json")
                if fields is None:
                    path.unlink()
                else:
                    report = read_json(path)
                    target = report
                    for field in fields[:-1]:
                        target = target[field]
                    target[fields[-1]] = value
                    updated = deepcopy(session)
                    updated["processes"][name]["sha256"] = sha256(write(path, report))
                    write(self.root / "session.json", updated)
                with self.assertRaises(CellRefusal) as failure:
                    refusal(self.root, scenario, identity)
                self.assertEqual(reason, failure.exception.reason)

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

    def test_a_green_job_cannot_replace_a_missing_or_skipped_step(self):
        for key, step in (("product/smoke/linux-x64", "Test: native package JIT on headless Linux SDK"),
                          ("product/smoke/linux-arm64", "Test: native package JIT on headless Linux SDK"),
                          ("desktop-packed/goldens", "Test: packed golden host refuses substituted assemblies"),
                          ("desktop-packed/showcase", "Test: collectible loads and packaged JPEG decoder")):
            row = next(row for row in self.rows if row.key == key)
            for state in ("missing", "skipped"):
                with self.subTest(key=key, state=state):
                    self.runs = deepcopy(self.campaign.runs)
                    job = next(j for j in self.runs[row.route].jobs if j["name"] == row.job)
                    job["steps"] = [s for s in job["steps"] if s["name"] != step]
                    job["steps"].append(dict(name=step, status="completed", conclusion="success"))
                    self.assertIn(key, self.complete["rows"])
                    if state == "missing":
                        job["steps"].pop()
                    else:
                        job["steps"][-1]["conclusion"] = state
                    self.refused(key, "MISSING_STEP")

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

    def test_no_callback_has_no_reported_drawable_timestamp_or_handler_state(self):
        for provider in ("cpp", "managed"):
            key = f"physical/{provider}-in-flight-close"
            control = observation("in-flight-close", IMAGE, provider, deferred=provider == "managed")
            self.record(provider, "in-flight-close", control)
            self.assertEqual("passed" if provider == "cpp" else "unqualified", self.passed()["rows"][key]["outcome"])
            for point in ("admitted", "pending" if provider == "cpp" else "drain"):
                for field, value in (("handlerObservedAt", 1.5), ("handlerOnMainThread", 1), ("presentedTime", 1.4),
                                     ("reportedDrawable", 5), ("atHandler", callback(5)["atHandler"]), ("called", False)):
                    with self.subTest(provider=provider, point=point, field=field):
                        changed = deepcopy(control)
                        events = changed["close"]
                        sample = (events[2]["drain"]["atDrainEnd"] if point == "drain"
                                  else events[int(point == "pending")]["drawable"])
                        sample[field] = value
                        self.record(provider, "in-flight-close", changed)
                        self.refused(key, "COCOA_CALLBACK")
            self.record(provider, "in-flight-close", control)

    def test_held_close_follows_before_close_and_reopened_windows_restart_the_sequence(self):
        for provider in ("cpp", "managed"):
            key = f"physical/{provider}-in-flight-close"
            control = observation("in-flight-close", IMAGE, provider)
            control["settles"][0]["drawable"].update(drawable=4, reportedDrawable=4)
            for event in control["close"]:
                if "drawable" in event:
                    event["drawable"].update(drawable=0, reportedDrawable=0)
                if "drain" in event:
                    event["drain"]["drawable"] = 0
                    event["drain"]["atDrainEnd"].update(drawable=0, reportedDrawable=0)
            self.record(provider, "in-flight-close", control)
            self.passed()
            for field in ("serial", "drawable"):
                with self.subTest(provider=provider, field=field):
                    changed = deepcopy(control)
                    first, dispose, retirement = changed["close"][:3]
                    drain = retirement.get("drain")
                    snapshots = ([drain, drain["atDrainEnd"]] if drain else [dispose["drawable"], retirement["drawable"]])
                    for sample in [first["drawable"], *snapshots]:
                        sample[field] = changed["frames"][0]["drawable"][field]
                        if field == "drawable" and sample.get("called"):
                            sample["reportedDrawable"] = sample[field]
                    self.record(provider, "in-flight-close", changed)
                    self.refused(key, "CLOSE_ACQUISITION")
            self.record(provider, "in-flight-close", control)

    def test_callback_identity_and_counters_agree_on_settled_measured_and_retired_drawables(self):
        control = observation("in-flight-close", IMAGE)
        key = "physical/cpp-in-flight-close"
        control["settles"][1]["drawable"].update(callback(0, False))
        control["settles"][1]["handlerWaitExpired"] = True
        self.record("cpp", "in-flight-close", control)
        self.passed()
        for reason, change in (
                ("COCOA_CALLBACK", lambda r: r["settles"][1]["drawable"].update(presentedTime=3)),
                ("COCOA_CALLBACK", lambda r: r["settles"][0]["drawable"].update(reportedDrawable=8)),
                ("COCOA_CALLBACK", lambda r: r["frames"][0]["drawable"].update(handlerObservedAt=0)),
                ("COCOA_CALLBACK", lambda r: r["close"][2]["drawable"].update(called=0)),
                ("COCOA_CALLBACK", lambda r: r["close"][2]["drawable"].update(called=2)),
                ("COCOA_CALLBACK", lambda r: r["close"][2]["drawable"].update(held=0)),
                ("COCOA_CALLBACK", lambda r: r["settles"][0].update(handlerWaitExpired=True)),
                ("COCOA_ACQUISITION", lambda r: r["settles"][0]["drawable"].update(drawable=2, reportedDrawable=2)),
                ("COCOA_LAST_DRAWABLE", lambda r: r["lastObservedDrawable"].update(serial=33))):
            with self.subTest(reason=reason):
                changed = deepcopy(control)
                change(changed)
                self.record("cpp", "in-flight-close", changed)
                self.refused(key, reason)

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

    def test_every_headless_cell_needs_its_stock_receipt(self):
        manifest = dict(abi=29, version="25.0.0")
        for rid, provider in (("linux-x64", "CppVulkanProvider"), ("linux-arm64", "CppVulkanProvider"),
                              ("win-x64", "CppVulkanProvider"), ("osx-arm64", "CppMetalProvider")):
            for mode in ("jit", "aot"):
                self.assertEqual(provider, self.complete["rows"][f"desktop-packed/{rid}/{mode}"]["stock"]["provider"])
            mode = "aot"
            root = self.root / rid
            identity = dict(abi=29, package=dict(version="25.0.0"), libraries={rid: dict(sha256="e" * 64)})
            cells(self, root, manifest, identity, rid)
            directory = root / f"gpu-packed-{rid}"
            row = next(row for row in self.rows if row.key == f"desktop-packed/{rid}/{mode}")
            cell(row, directory, manifest, identity)
            evidence = directory / mode / "evidence"
            vulkan = rid != "osx-arm64"
            for file, reason, change in (
                    ("stock", "STOCK_RECEIPT", None),
                    ("cell", "STOCK_RECEIPT", lambda r: r.pop("stockExit")),
                    ("cell", "PLAYER_EXIT", lambda r: r.update(stockExit=1)),
                    ("cell", "PACKED_REFUSAL", lambda r: r["negative"].pop("stockManagedProvider")),
                    ("stock", "STOCK_DEFAULT", lambda r: r.update(backend="Direct3D11Native")),
                    ("stock", "STOCK_DEFAULT", lambda r: r["started"].update(selectionSource="EnvironmentOverride")),
                    ("stock", "FEATURE_WITNESS", lambda r: r["packed"]["gpu"].pop("compute")),
                    ("stock", "NATIVE_HASH", lambda r: r["started"]["nativeModule"].update(sha256="0" * 64)),
                    *([("stock", "VALIDATION_MODE", lambda r: r["started"]["validation"].update(observedMode="Off"))] if vulkan else []),
                    *([("stock", "LOADER_WITNESS", lambda r: r["packed"]["windowsVulkan"]["driver"].update(sha256="0" * 64))]
                      if rid == "win-x64" else [])):
                path = evidence / f"{file}.json"
                original = path.read_bytes()
                if change is None:
                    path.unlink()
                else:
                    report = read_json(path)
                    change(report)
                    write(path, report)
                with self.subTest(rid=rid, file=file, reason=reason), self.assertRaises(CellRefusal) as failure:
                    cell(row, directory, manifest, identity)
                self.assertEqual(reason, failure.exception.reason)
                path.write_bytes(original)

    def test_showcase_replays_presentation_and_checks_the_entire_raw_receipt(self):
        for stock, other in STOCK_AND_OTHER:
            with self.subTest(stock=stock), patch.object(packed_gpu_window, "STOCK_HOST", stock):
                self.replay_showcase(self.root / stock, other)

    def replay_showcase(self, root, other):
        root.mkdir()
        for name in ("native.nupkg", "khaoz_native.dll", "inventory.json"):
            (root / name).write_bytes(name.encode())
        write(root / "manifest.json", dict(inventory_sha256=sha256(root / "inventory.json")))
        identity, receipt = player(self, root, root, root / "khaoz_native.dll", "native.nupkg", "25.0.0", 29, SOURCE)

        class Local:
            def get(self, route, name):
                return root / name
        showcase(Local(), identity)
        original = read_json(receipt)
        for change, reason in (("fault", "WINDOW_PRESENT"), ("host", "WINDOW_HOST"), ("variable", "PLAYER_ENVIRONMENT"),
                               ("raw", "SHOWCASE_RECEIPT_HASH")):
            with self.subTest(change=change):
                report = deepcopy(original)
                if change == "fault":
                    report["captures"][0]["observed"]["driverResult"] = -4
                elif change == "host":
                    report.update(opened(other))
                elif change == "variable":
                    report["environment"]["KE_WINDOW_PROVIDER"] = "native"
                else:
                    report["worldFrames"] += 1
                write(receipt, report)
                with self.assertRaises(CellRefusal) as failure:
                    showcase(Local(), identity)
                self.assertEqual(reason, failure.exception.reason)

        write(receipt, original)
        managed = receipt.with_name("showcase-managed.json")
        variant = read_json(managed) | dict(renderers=["Native"])
        with self.assertRaises(CellRefusal) as failure:
            write(managed, variant)
            showcase(Local(), identity)
        self.assertEqual("RENDERER", failure.exception.reason)

    def test_packed_cocoa_receipt_is_bound_to_the_staged_image(self):
        kit = runpy.run_path(str(SCRIPTS / "tests/packed-gpu-window.test.py"))
        fixture = kit["WindowReceiptTests"]()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        report, (_, session, images, version, abi, _, digest, log, _) = fixture.fixture("cocoa")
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
        for stock, other in STOCK_AND_OTHER:
            with self.subTest(stock=stock), patch.object(packed_gpu_window, "STOCK_HOST", stock):
                write(folder / "window.json", fixture.fixture("cocoa", stock)[0])
                cell(row, self.root, manifest, identity)
                write(folder / "window.json", fixture.fixture("cocoa", other)[0])
                with self.assertRaises(CellRefusal) as caught:
                    cell(row, self.root, manifest, identity)
                self.assertEqual("WINDOW_HOST", caught.exception.reason)
        write(folder / "window.json", report)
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

    def test_a_relabelled_index_cannot_reuse_a_receipt_from_another_commit(self):
        self.passed()
        later = dict(SOURCE, commit="1" * 40)
        self.identity["source"] = self.physical["source"] = later
        for name in self.physical["observations"]:
            with self.subTest(name=name):
                self.refused("physical/" + name, "MANAGED_SOURCE")

    def test_physical_receipt_identifies_every_loaded_assembly(self):
        key = "physical/managed-retina-resize"
        control = observation("retina-resize", IMAGE, "managed")
        self.assertEqual(control["assemblies"], self.passed()["rows"][key]["assemblies"])
        required = ("MetalWindowSmoke", "KhaozEngine.Gpu", "KhaozEngine.Gpu.Metal", "KhaozEngine.Windowing", "KhaozEngine.Native")
        smoke, dependency = "MetalWindowSmoke", "KhaozEngine.Diagnostics"
        for case, reason, change in (
                ("old receipt", "MANAGED_RECORD", lambda r: r.pop("assemblies")),
                ("list", "MANAGED_RECORD", lambda r: r.update(assemblies=list(r["assemblies"]))),
                ("no commit", "MANAGED_RECORD", lambda r: r["assemblies"][smoke].update(commit=None)),
                ("short commit", "MANAGED_RECORD", lambda r: r["assemblies"][smoke].update(commit="a" * 39)),
                ("unqualified build", "MANAGED_RECORD", lambda r: r["assemblies"][smoke].update(commit="a" * 40 + ".unqualified")),
                ("no digest", "MANAGED_RECORD", lambda r: r["assemblies"][dependency].pop("sha256")),
                ("numeric digest", "MANAGED_RECORD", lambda r: r["assemblies"][dependency].update(sha256=int("4" * 64))),
                ("path as name", "MANAGED_RECORD", lambda r: r["assemblies"].update({"/KhaozEngine.Gpu": r["assemblies"][smoke]})),
                *((name, "MANAGED_MISSING", lambda r, name=name: r["assemblies"].pop(name)) for name in required),
                *((name, "MANAGED_SOURCE", lambda r, name=name: r["assemblies"][name].update(commit="1" * 40))
                  for name in (*required, dependency))):
            with self.subTest(case=case, reason=reason):
                changed = deepcopy(control)
                change(changed)
                self.record("managed", "retina-resize", changed)
                self.refused(key, reason)

    def test_a_window_pair_comes_from_the_files_the_probe_gave_the_stock_host(self):
        profile = "linux-arm64-x11"
        rows = {(host, provider): on_profile(vulkan_receipt(provider, host), profile, "X11")
                for host, _ in STOCK_AND_OTHER for provider in ("managed", "cpp")}
        expected = run_record(rows["silk", "cpp"])
        stage = expected["stage"]
        stage["reused_objects"] = 0
        rid = stage["rid"]
        producer = dict(stage["producer"], branch="feature/offline",
                        rid_artifacts={rid: stage["producer"]["rid_artifacts"]["khaoz-native-stage-" + rid]})
        identity = dict(source=stage["consumer_source"], producer=producer,
                        libraries={rid: {key: stage[key] for key in ("sha256", "abi", "rid")}})
        row = next(row for row in self.rows if row.route == "vulkan-window-system-probe" and row.name == profile)

        def smoke(command, env, **unused):
            host = {"silk": "silk", "native": "sdl"}[env["KE_WINDOW_PROVIDER"]]
            write(Path(command[-1]), rows[host, command[2]])
            return SimpleNamespace(returncode=0)

        for stock, other in STOCK_AND_OTHER:
            with self.subTest(stock=stock), patch.object(packed_gpu_window, "STOCK_HOST", stock):
                folder = self.root / stock
                write(folder / f"profile-{profile}-expected.json", expected)
                write(folder / "profile-stage.json", stage)
                with patch.object(subprocess, "run", smoke):
                    for host, provider in rows:
                        PROBE.run_provider("smoke.dll", folder, profile, "X11", host, provider, {})
                self.assertEqual(["managed", "cpp"], vulkan_pair(row, folder, identity)["providers"])
                for provider in ("managed", "cpp"):
                    shutil.copyfile(folder / f"profile-{profile}-{other}-{provider}.json",
                                    folder / f"profile-{profile}-{provider}.json")
                with self.assertRaises(CellRefusal) as caught:
                    vulkan_pair(row, folder, identity)
                self.assertEqual("WINDOW_PAIR", caught.exception.reason)

    def test_gate_three_takes_physical_receipts_from_the_stock_host_only(self):
        windows = self.identity["libraries"]["win-x64"] = dict(sha256="7" * 64, abi=1, rid="win-x64")

        def cocoa(provider, host):
            return observation("retina-resize", IMAGE, provider, host=host)

        def vulkan(provider, host):
            row = vulkan_receipt(provider, host)
            row["instanceFeatures"]["surfaceExtension"] = "VK_KHR_win32_surface"
            return dict(row, windowKind="Win32", driverId=4, frames=[], loadedNative=windows, abi=windows["abi"],
                        deviceLoss=None, cleanupError=None)

        def check(scenario, receipt, provider, stock, other):
            control = receipt(provider, stock)
            wrong_route, = {"borrowed-handles", "platform-window"} - {control["windowRoute"]}
            for case, reason, change in (
                    ("no host", "WINDOW_HOST", lambda r: r.pop("windowHost")),
                    ("other host", "WINDOW_HOST", lambda r: r.update(receipt(provider, other))),
                    ("no route", "WINDOW_ROUTE", lambda r: r.pop("windowRoute")),
                    ("other route", "WINDOW_ROUTE", lambda r: r.update(windowRoute=wrong_route))):
                with self.subTest(stock=stock, scenario=scenario, provider=provider, case=case):
                    self.record(provider, scenario, control)
                    self.passed()
                    changed = deepcopy(control)
                    change(changed)
                    self.record(provider, scenario, changed)
                    self.refused(f"physical/{provider}-{scenario}", reason)
            self.record(provider, scenario, control)

        for stock, other in STOCK_AND_OTHER:
            with patch.object(packed_gpu_window, "STOCK_HOST", stock):
                self.physical["observations"].clear()
                self.record_captures()
                for scenario, receipt in (("retina-resize", cocoa), ("win-x64-Win32", vulkan)):
                    for provider in ("cpp", "managed"):
                        check(scenario, receipt, provider, stock, other)

    def captures(self, image, change=lambda name, receipt: None):
        folder = self.root / "captures"
        for name in COCOA:
            provider, scenario = name.split("-", 1)
            receipt = observation(scenario, image, provider, host="sdl")
            change(name, receipt)
            write(folder / f"metal-{name}.json", receipt)
        return folder

    def test_sdl_captures_form_their_own_set_with_the_same_checks(self):
        def check(host="sdl", change=lambda name, receipt: None):
            results = cocoa_captures(self.captures(IMAGE, change), IMAGE, SOURCE["commit"], host)
            return {name: row.get("reason", row["outcome"]) for name, row in results.items()}

        self.assertEqual(dict.fromkeys(COCOA, "passed"), check())
        self.assertEqual(dict.fromkeys(COCOA, "WINDOW_HOST"), check("silk"))
        for name, route in (("cpp-in-flight-close", "borrowed-handles"), ("managed-in-flight-close", "platform-window")):
            with self.subTest(name=name):
                swapped = check(change=lambda row, receipt: row == name and receipt.update(windowRoute=route))
                self.assertEqual(dict.fromkeys(COCOA, "passed") | {name: "WINDOW_ROUTE"}, swapped)
        mixed = check(change=lambda name, receipt: name.startswith("cpp-retina") and
                      receipt["assemblies"]["KhaozEngine.Windowing"].update(sha256="3" * 64))
        self.assertEqual(dict.fromkeys(COCOA, "MANAGED_MIXED"), mixed)
        dark = check(change=lambda name, receipt: name == "cpp-in-flight-close" and
                     receipt["frames"][0]["drawable"].update(presentedTime=0))
        self.assertEqual("VISIBLE_PRESENT", dark["cpp-in-flight-close"])

    def test_the_capture_check_exits_by_the_requested_host(self):
        library = self.root / "libkhaoz_native.dylib"
        library.write_bytes(b"verified library")
        folder = self.captures(dict(sha256=sha256(library), abi=abi_version(), rid="osx-arm64"))
        command = [sys.executable, "-B", str(SCRIPTS / "check-metal-window-receipts.py"), "--receipts", str(folder),
                   "--library", str(library), "--commit", SOURCE["commit"]]
        exits = {host: subprocess.run([*command, *host], capture_output=True).returncode
                 for host in (("--host", "sdl"), ("--host", "silk"), ())}
        self.assertEqual({("--host", "sdl"): 0, ("--host", "silk"): 1, (): 2}, exits)

    def test_physical_receipts_come_from_one_build(self):
        for name in ("MetalWindowSmoke", "KhaozEngine.Gpu.Metal"):
            with self.subTest(name=name):
                other = observation("in-flight-close", IMAGE)
                other["assemblies"][name]["sha256"] = "3" * 64
                self.record("cpp", "in-flight-close", other)
                for key in self.physical["observations"]:
                    self.refused("physical/" + key, "MANAGED_MIXED")
        other = observation("in-flight-close", IMAGE)
        other["assemblies"]["KhaozEngine.Optional"] = dict(other["assemblies"]["MetalWindowSmoke"], sha256="3" * 64)
        self.record("cpp", "in-flight-close", other)
        self.passed()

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

    def test_live_golden_delta_and_rounding_must_fit_the_portability_budget(self):
        (self.root / "scene.vulkan-native.txt").write_text("0.1989 0 0\n" * 576)
        (self.root / "scene.metal-native.txt").write_text("0 0 0\n" * 576)
        log = self.root / "deltas.txt"
        log.write_text("scene worst=0.001\n")
        self.assertIn("scene", portability(self.root, [log], self.root))
        log.write_text("scene worst=0.0011\n")
        with self.assertRaises(CellRefusal) as caught:
            portability(self.root, [log], self.root)
        self.assertEqual("PORTABILITY_BOUND", caught.exception.reason)
        log.write_text("")
        with self.assertRaises(CellRefusal) as caught:
            portability(self.root, [log], self.root)
        self.assertEqual("PORTABILITY_CENSUS", caught.exception.reason)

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
