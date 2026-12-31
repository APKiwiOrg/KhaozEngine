"""Qualified Metal evidence rejects substituted native images and keeps refusals red."""
import hashlib
import json
import os
import runpy
import struct
import subprocess
import sys
from pathlib import Path
import tempfile
import textwrap
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

sys.path[:0] = [str(Path(__file__).resolve().parents[1]), str(Path(__file__).resolve().parent)]
from gpu_suite_stage import abi_version, check_loaded
from metal_suite_receipt import ROSTER, attach_unsupported_proofs, candidate_failures, candidate_filter, receipt
from packed_gpu_gate_workflows import EXECUTE, Call, Context, Dispatch, Document
from vulkan_suite_results import TRX


REPO = Path(__file__).resolve().parents[2]
WORKFLOWS = {path.name: path.read_text() for path in (REPO / ".github/workflows").glob("*.yml")}


class NativeLibraryTests(unittest.TestCase):
    """A job that runs a C++ backend has the verified library or fails. A host build has no gpu domain."""

    FETCH = "actions/download-artifact@"
    SELECT = "./.github/actions/physics-test-stage"

    def call(self, file, trigger="workflow_dispatch", **inputs):
        planned = {"cross-platform-gpu.yml/legs/pick": EXECUTE}
        return Call(Dispatch(WORKFLOWS, REPO, planned), file, trigger, inputs)

    def staging(self, call, job, matrix):
        """Whether the job fetches a stage and what it then allows, per step that selects a library."""
        context = Context(call, job, matrix)
        fetched, selected = [], []
        for step in call.jobs[job]["steps"]:
            context.step, given = step, step.get("with") or {}
            uses = step.get("uses", "")
            if uses.startswith(self.FETCH) and "stage" in str(given.get("name")):
                fetched.append(context.holds(context.condition(step.get("if", True))))
            elif uses == self.SELECT and context.holds(context.condition(step.get("if", True))):
                selected.append((context.value(given.get("source", "hosted")), context.value(given.get("allow-host-build", "false"))))
        return fetched, [(source, str(allowed).lower()) for source, allowed in selected]

    def test_every_matrix_job_with_a_cpp_backend_requires_the_verified_library(self):
        for inputs in ({}, dict(planFor="pull_request"), dict(planFor="merge_group"), dict(bake=True),
                       dict(renderTestFilter="FullyQualifiedName~Golden"),
                       dict(vulkanImplementation="both", metalImplementation="both")):
            call = self.call("cross-platform-gpu.yml", **inputs)
            rows = call.matrices("gpu-golden")
            for row in rows:
                with self.subTest(inputs=inputs, leg=row["leg"], provider=row["provider"], shard=row["shard"]):
                    fetched, selected = self.staging(call, "gpu-golden", row)
                    if row["metalEvidence"] and row["provider"] == "candidate":
                        self.assertEqual([], selected)
                    else:
                        self.assertEqual(([True], [("hosted", "false")]), (fetched, selected))
                    context = Context(call, "gpu-golden", row)
                    context.step = next(step for step in call.jobs["gpu-golden"]["steps"]
                                        if step.get("name") == "Test: native physics canary")
                    self.assertTrue(context.holds(context.condition(context.step["if"])), "the canary proves the library")
            self.assertTrue({"metal-native", "vulkan-native"} <= {row["leg"] for row in rows})

    def test_a_product_ci_call_takes_the_stage_of_its_own_run(self):
        call = self.call("cross-platform-gpu.yml", "workflow_call", **{"pr-stage-source": "current"})
        for row in call.matrices("gpu-golden"):
            self.assertEqual(([False], [("current", "false")]), self.staging(call, "gpu-golden", row), row["leg"])

    def test_the_sync_and_bench_vulkan_jobs_require_the_verified_library(self):
        for provider in ("stock", "control", "candidate"):
            row = dict(provider=provider, providerSuffix="", vulkanEvidence=provider != "stock")
            call = self.call("gpu-vulkan-sync.yml", "workflow_call", matrix=json.dumps([row]))
            self.assertEqual(([True], [("hosted", "false")]), self.staging(call, "sync", row), provider)
        bench = Document("gpu-hosted-bench.yml", WORKFLOWS["gpu-hosted-bench.yml"]).read()["jobs"]["bench"]
        select = next(step for step in bench["steps"] if step.get("uses") == self.SELECT)
        self.assertNotIn("allow-host-build", select["with"])

    def test_only_a_run_without_the_cpp_backend_tolerates_a_missing_stage(self):
        call = self.call("cross-platform-gpu.yml")
        for job, rid, optional in (("vulkan-stage", "linux-x64", False), ("macos-physics-stage", "osx-arm64", True),
                                   ("windows-physics-stage", "win-x64", True)):
            step = next(step for step in call.jobs[job]["steps"] if step.get("id") == "stage")
            for needed in (True, False) if optional else (True,):
                with self.subTest(job=job, needed=needed), tempfile.TemporaryDirectory() as directory:
                    root = Path(directory)
                    (root / "python3").write_text("#!/bin/sh\nexit 22\n")
                    (root / "python3").chmod(0o755)
                    (root / "output").touch()
                    env = {**os.environ, "PATH": f"{root}{os.pathsep}{os.environ['PATH']}",
                           "GITHUB_OUTPUT": str(root / "output"), "GPU_LIBRARY": str(needed).lower(),
                           "EARLY_LIBRARY": "true"}
                    result = subprocess.run(["bash", "-eo", "pipefail", "-c", step["run"]], env=env, capture_output=True)
                    self.assertEqual(22 if needed else 0, result.returncode)
                    self.assertNotIn("available", (root / "output").read_text())
            if optional:
                context = Context(self.call("cross-platform-gpu.yml", legs="all"), job)
                context.step = step
                self.assertEqual(True, context.value(step["env"]["GPU_LIBRARY"]), job)

    def test_a_run_without_a_choice_sets_no_provider_variable(self):
        for inputs, expected in (({}, {("", "")}), (dict(bake=True), {("", "")}), (dict(planFor="pull_request"), {("", "")}),
                                 (dict(vulkanImplementation="both", metalImplementation="control"),
                                  {("control", ""), ("candidate", ""), ("", "control")})):
            call = self.call("cross-platform-gpu.yml", **inputs)
            suite = next(step for step in call.jobs["gpu-golden"]["steps"] if step.get("id") == "suite")
            seen = set()
            for row in call.matrices("gpu-golden"):
                context = Context(call, "gpu-golden", row)
                context.step = suite
                seen.add(tuple(context.value(suite["env"][f"KE_{api}_TEST_PROVIDER"]) for api in ("VULKAN", "METAL")))
            self.assertEqual(expected, seen, inputs)


class SuiteStageTests(unittest.TestCase):
    """The test hosts that the suite step of a Metal job starts, in order, with a stub for dotnet."""

    DOTNET = """
import json, os, pathlib, sys
import xml.etree.ElementTree as ET
target = pathlib.Path(sys.argv[2])
paths = [pathlib.Path(p.get("Path")) for p in ET.parse(target).iter("Project")] if target.suffix == ".slnx" else [target]
names = sorted(path.stem for path in paths if path.stem.endswith("Tests"))
listing = "--list-tests" in sys.argv
with open("hosts.jsonl", "a") as log:
    log.write(json.dumps(["listing"] if listing else names) + chr(10))
if listing:
    print("The following Tests are available:", *os.environ["LISTED"].split(), sep=chr(10) + "    ")
else:
    with open("filters", "a") as log:
        log.write(sys.argv[sys.argv.index("--filter") + 1] + chr(10))
sys.exit(not listing and os.environ["FAILS"] in names)
"""
    EDITOR, RENDER, LISTING = ["KhaozEngine.MapEditor.Tests"], ["KhaozEngine.Render.Tests"], ["listing"]
    MOVED = ["KhaozEngine.MapDoc.Physics.Tests", "KhaozEngine.Movement.Tests", "KhaozEngine.WorldData.Tests"]
    PLAN = runpy.run_path(str(REPO / "scripts/gpu-test-shards.py"))

    def hosts(self, shard, fails="", listed=True, **inputs):
        """Whether the step passed, the test projects of each host it started and the filter of each one that runs tests."""
        call = NativeLibraryTests().call("cross-platform-gpu.yml", legs="metal-native", **inputs)
        row, = (row for row in call.matrices("gpu-golden") if row["shard"] == shard)
        context = Context(call, "gpu-golden", row)
        context.step = suite = next(step for step in call.jobs["gpu-golden"]["steps"] if step.get("id") == "suite")
        names = [value + ("Row" if op == "~" else "") for op, value in self.PLAN["NATIVE_RESOURCE_UPLOAD"]]
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for name in ("scripts", "KhaozEngine.slnx"):
                (root / name).symlink_to(REPO / name)
            stub = root / "bin/dotnet"
            stub.parent.mkdir()
            stub.write_text(f"#!{sys.executable}\n{self.DOTNET}")
            stub.chmod(0o755)
            # The receipt of a comparison has its own tests, so this step records none.
            env = {**os.environ, **{name: str(context.value(value)) for name, value in suite["env"].items()},
                   "KE_METAL_SUITE_EVIDENCE": "", "PATH": f"{stub.parent}{os.pathsep}{os.environ['PATH']}",
                   "PYTHONDONTWRITEBYTECODE": "1", "LISTED": " ".join(names) if listed else "", "FAILS": fails}
            run = subprocess.run(["bash", "--noprofile", "--norc", "-eo", "pipefail", "-c", suite["run"]], cwd=root,
                                 env=env, capture_output=True, text=True)
            started = [json.loads(line) for line in (root / "hosts.jsonl").read_text().splitlines()]
            return run.returncode == 0, started, (root / "filters").read_text().splitlines()

    def test_projects_1_runs_map_editor_alone_and_first_then_its_projects_then_its_guarded_slice(self):
        every = [self.EDITOR, self.MOVED, self.LISTING, self.RENDER]
        for label, options, passes, stages in (
            ("green", {}, True, every),
            ("MapEditor failed", {"fails": self.EDITOR[0]}, False, every),
            ("a moved project failed", {"fails": self.MOVED[0]}, False, every),
            ("the slice failed", {"fails": self.RENDER[0]}, False, every),
            ("the guard refused the listing", {"listed": False}, False, every[:-1]),
            ("the candidate", {"metalImplementation": "candidate"}, True, every[2:]),
        ):
            with self.subTest(label):
                passed, started, filters = self.hosts("projects-1", **options)
                self.assertEqual((passes, stages), (passed, started))
                self.assertEqual(stages[-1] == self.RENDER,
                                 self.PLAN["slice_filter"]("metal-native", "projects-1") in filters[-1])
                self.assertFalse([text for text in filters if "MacLanding" in text], "only a landing leaves tests out")

    def test_a_landing_takes_from_the_ordinary_projects_only_what_needs_a_mac(self):
        landing = {Path(path).stem for path in self.PLAN["landing_projects"](REPO / "KhaozEngine.slnx")}
        passed, started, filters = self.hosts("projects-1", planFor="merge_group")
        self.assertEqual((True, [self.EDITOR, sorted(landing - set(self.EDITOR)), self.LISTING, self.RENDER]), (passed, started))
        self.assertEqual([True, True, False], [self.PLAN["LANDING_FILTER"] in text for text in filters])
        self.assertTrue(all(self.PLAN["FULL_FILTER"] in text for text in filters))
        self.assertIn(self.PLAN["slice_filter"](self.PLAN["METAL_LANDING"], "projects-1"), filters[-1])
        self.assertEqual((True, [self.LISTING, self.RENDER]), self.hosts("render-1", planFor="merge_group")[:2])

    def test_a_single_job_runs_map_editor_alone_and_then_every_other_project(self):
        tests = {Path(path).stem for path in self.PLAN["solution_test_projects"](REPO / "KhaozEngine.slnx").values()}
        passed, (first, *others), _ = self.hosts("", bake=True, fails=self.EDITOR[0])
        self.assertEqual((False, self.EDITOR), (passed, first))
        self.assertEqual([sorted(tests - set(self.EDITOR))], others)


class StageTests(unittest.TestCase):
    def test_the_part_with_the_cocoa_contracts_fetches_or_builds_its_pair_and_no_other_part_waits(self):
        repo = Path(__file__).resolve().parents[2]
        workflow = (repo / ".github/workflows/cross-platform-gpu.yml").read_text()
        jobs = Document("cross-platform-gpu.yml", workflow).read()["jobs"]
        golden = jobs["gpu-golden"]
        product = (repo / ".github/workflows/product-ci.yml").read_text()
        native = product.split("\n  native-build-linux-x64:\n", 1)[1].split("\n  native-build-linux-arm64:\n", 1)[0]
        self.assertEqual([], [job for job in golden["needs"] if "macos" in jobs[job]["runs-on"]])

        legs = [{"os": "macos-26", "runner": "macos-26", "backend": "metal-native", "fullSuite": "landing"}]
        outputs = subprocess.run([sys.executable, repo / "scripts/gpu-test-shards.py", "expand"],
                                 env={**os.environ, "EVENT": "workflow_dispatch", "WANT": "metal-native",
                                      "METAL_IMPLEMENTATION": "both", "BAKE": "false", "RENDER_FILTER": "",
                                      "RENDERER": "ordinary", "PHYSICS_STAGE_AVAILABLE": "false"},
                                 input=json.dumps(legs), text=True, check=True, capture_output=True).stdout
        plan = dict(line.split("=", 1) for line in outputs.splitlines())
        rows = json.loads(plan["matrix"])["include"]
        self.assertEqual({"control", "candidate"}, {row["provider"] for row in rows if row.get("metalWindowContracts")})
        for row in rows:
            self.assertEqual(bool(row.get("metalWindowContracts")),
                             row["testFilter"].endswith("&Category!=MetalWindowQualification"))

        scoped_run = runpy.run_path(str(repo / "scripts/tests/ci-product-build.test.py"))["ScopedRun"]
        names = ["Fetch the Metal Cocoa test fixture", "Install the pinned native build tools",
                 "Build the Metal Cocoa test fixture", "Test: Metal Cocoa window contracts"]
        steps = [step for step in golden["steps"] if step.get("name") in names]
        self.assertEqual(names, [step["name"] for step in steps])
        for found, contracts, expected in (("true", True, [names[0], names[3]]), ("false", True, names), ("", True, names),
                                           ("", False, [])):
            context = scoped_run({"matrix.metalWindowContracts": contracts, "steps.window-fixture.outputs.found": found})
            with self.subTest(found=found, contracts=contracts):
                self.assertEqual(expected, [step["name"] for step in steps if context.holds(context.condition(step["if"]))])
        fetch, _, build, contracts = steps
        run = contracts["run"]
        # The receipt and the library folder come from the physics-test-stage action, which every Product CI call runs before.
        self.assertIn('metal-window-fixture.py "${KE_PHYSICS_STAGE_QUALIFICATION:-}" "${KhaozNativeLibPath:-}"', fetch["run"])
        self.assertIn('"$RUNNER_TEMP/metal-window-fixture" >> "$GITHUB_OUTPUT"', fetch["run"])
        self.assertIn('-B "$RUNNER_TEMP/metal-window-fixture" --preset macos-arm64', build["run"])

        lookup = runpy.run_path(str(repo / "scripts/metal-window-fixture.py"))
        product_upload = native.split(f"          name: {lookup['ARTIFACT']}\n", 1)[1]
        self.assertIn("if: ${{ !matrix.takeover && matrix.rid == 'osx-arm64' }}\n        with:",
                      native.split(f"          name: {lookup['ARTIFACT']}\n")[0])
        pair = {"KE_METAL_WINDOW_PRODUCT_LIBRARY": "libkhaoz_native.dylib",
                "KE_METAL_WINDOW_FIXTURE_LIBRARY": "libkhaoz_gpu_window_fixture.dylib"}
        self.assertEqual(set(pair.values()), lookup["LIBRARIES"])
        for variable, library in pair.items():
            self.assertIn(f"${{{{ env.BUILD_DIR }}}}/{library}", product_upload)
            self.assertEqual(contracts["env"][variable], f"${{{{ runner.temp }}}}/metal-window-fixture/{library}")

        required = runpy.run_path(str(repo / "native/scripts/check-required-tests.py"))["REQUIRED"]
        for roster, suite in (("window_qualification", "managed-metal-window-qualification"),
                              ("window_capture", "managed-metal-window-capture")):
            self.assertIn(f"run_contracts {roster} {suite} ", run)
            self.assertEqual({case.split("(")[0] for case in required[suite]}, set(ROSTER[roster]))

    def test_verified_candidate_builds_when_the_independent_host_stage_is_missing(self):
        repo = Path(__file__).resolve().parents[2]
        workflow = (repo / ".github/workflows/cross-platform-gpu.yml").read_text()
        golden = workflow.split("\n  gpu-golden:\n", 1)[1].split("\n  gpu-vulkan-sync:\n", 1)[0]
        select_step = golden.split("      - name: Select the verified Metal candidate for the build\n", 1)[1]
        fallback_step = select_step.split("      - uses: ./.github/actions/physics-test-stage\n", 1)[1]
        self.assertIn("!(matrix.metalEvidence && matrix.provider == 'candidate')", fallback_step.splitlines()[0])

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            artifact = root / "metal-suite-native"
            artifact.mkdir()
            library = artifact / "libkhaoz_native.dylib"
            library.write_bytes(struct.pack("<8I", 0xFEEDFACF, 0x0100000C, 0, 6, 0, 0, 0, 0))
            source = dict(commit="a" * 40, tree="b" * 40, native_inputs="c" * 40)
            digest = hashlib.sha256(library.read_bytes()).hexdigest()
            qualification = dict(rid="osx-arm64", abi=abi_version(), size=library.stat().st_size, sha256=digest,
                                 consumer_source=source, producer_source=source,
                                 producer=dict(repository="APKiwiOrg/KhaozEngine", workflow="product-ci.yml",
                                               run=1, attempt=1))
            (artifact / "qualification.json").write_text(json.dumps(qualification))

            python = root / "python3"
            python.write_text("#!" + sys.executable + "\n" + textwrap.dedent("""
                import json, os, runpy, sys
                from pathlib import Path

                script = sys.argv[2]
                if script.endswith("resolve-native-stage.py"):
                    sys.exit(22)
                if script.endswith("metal-suite-evidence.py"):
                    script = Path(os.environ["FIXTURE_REPO"]) / script
                    sys.path.insert(0, str(script.parent))
                    main = runpy.run_path(str(script))["main"]
                    main.__globals__["pack_source_identity"] = lambda: json.loads(os.environ["FIXTURE_SOURCE"])
                    sys.argv = sys.argv[2:]
                    sys.exit(main())
                os.execv(sys.executable, [sys.executable, *sys.argv[1:]])
                """))
            python.chmod(0o755)
            dotnet = root / "dotnet"
            dotnet.write_text('#!/bin/sh\ntest "$KhaozNativeLibPath" = "$FIXTURE_CANDIDATE"\n')
            dotnet.chmod(0o755)
            env_file = root / "github-env"
            env = {**os.environ, "PATH": f"{root}{os.pathsep}{os.environ['PATH']}",
                   "RUNNER_TEMP": str(root), "GITHUB_ENV": str(env_file), "GITHUB_ACTIONS": "true",
                   "KhaozNativeLibPath": "", "PHYSICS_STAGE_REQUIRED": "true",
                   "FIXTURE_REPO": str(repo), "FIXTURE_SOURCE": json.dumps(source),
                   "FIXTURE_CANDIDATE": str(artifact.resolve())}

            def run_step(name):
                step = golden.split(f"      - name: {name}\n", 1)[1].split("\n      - ", 1)[0]
                lines = step.split("        run: |\n", 1)[1].splitlines()
                body = "\n".join(line[10:] for line in lines if line.startswith("          "))
                subprocess.run(["bash", "-e", "-c", body], cwd=root, env=env, check=True)
                env.update(line.split("=", 1) for line in env_file.read_text().splitlines())

            build = ["sh", repo / "scripts/build-release-tests.sh",
                     "KhaozEngine.WorldData.Tests/KhaozEngine.WorldData.Tests.csproj"]
            cold = subprocess.run(build, cwd=root, env=env, capture_output=True)
            self.assertEqual(cold.returncode, 22)
            run_step("Select the verified Metal candidate for the build")
            subprocess.run(build, cwd=root, env=env, check=True)

            host = root / "suite/bin/Release/net10.0"
            host.mkdir(parents=True)
            for name in ("testhost.dll", "KhaozEngine.Native.dll"):
                (host / name).touch()
            run_step("Stage the verified Metal library into the test outputs")
            staged = host / "runtimes/osx-arm64/native/libkhaoz_native.dylib"
            self.assertEqual(hashlib.sha256(staged.read_bytes()).hexdigest(), digest)
            self.assertEqual(env["KhaozNativeLibPath"], "")

    def test_loaded_image_must_match_rid_digest_abi_and_path(self):
        with tempfile.TemporaryDirectory() as root:
            staged = Path(root) / "runtimes/osx-arm64/native/libkhaoz_native.dylib"
            identity = {"rid": "osx-arm64", "sha256": "af" * 32, "abi": 15}
            loaded = {**identity, "path": str(staged)}
            self.assertEqual([], check_loaded(identity, staged, loaded))
            for key, replacement, refusal in (
                    ("rid", "linux-arm64", "NATIVE_RID_MISMATCH"),
                    ("sha256", "00" * 32, "NATIVE_DIGEST_MISMATCH"),
                    ("abi", 14, "NATIVE_ABI_MISMATCH"),
                    ("path", str(staged.with_name("another.dylib")), "NATIVE_LOADED_PATH_MISMATCH")):
                with self.subTest(key=key):
                    self.assertEqual([refusal], check_loaded(identity, staged, {**loaded, key: replacement}))


class AttributionTests(unittest.TestCase):
    def test_candidate_refusal_preserves_the_failure_and_identifies_the_owner(self):
        boundary = '[{"reason":"TimestampUnsupported","call":"CreateTimestampPool"}]'
        row = {"assembly": "KhaozEngine.Render.Tests", "method": "N.M", "test": "N.M",
               "execution": "execution", "case_id": "case", "outcome": "Failed", "boundary": [boundary]}
        failures = candidate_failures([row], "candidate")
        self.assertEqual("T6 S6", failures[0]["owner"])
        self.assertEqual("Failed", failures[0]["outcome"])
        self.assertEqual("case", failures[0]["case_id"])
        self.assertEqual("unattributed", candidate_failures([row], "control")[0]["owner"])

    def test_headless_presentation_and_window_admission_have_distinct_owners(self):
        for command, reason, owner in (
                ("Present", "PresentationNotImplemented", "unattributed"),
                ("ResizeSwapchain", "PresentationNotImplemented", "unattributed"),
                ("SyncToVerticalBlank", "PresentationNotImplemented", "unattributed"),
                ("CreateForWindow", "CandidateHeadlessOnly", "T8")):
            with self.subTest(command=command):
                boundary = json.dumps([{"reason": reason, "call": command}])
                row = {"assembly": "KhaozEngine.Render.Tests", "method": "N.M", "test": "N.M",
                       "execution": "execution", "case_id": "case", "outcome": "Failed", "boundary": [boundary]}
                self.assertEqual(owner, candidate_failures([row], "candidate")[0]["owner"])


    def test_bundled_refusal_under_the_shader_override_keeps_its_production_family(self):
        override = "KhaozEngine.Tests.Gpu.ShaderOverrideGpuDevice.CreateShaders"
        temporal = "KhaozEngine.Render3D.Rendering.TemporalSplitResolve.Bind"
        boundary = json.dumps([{"reason": "CompiledProgramsUnavailable", "call": "CreateShaders", "caller": override,
                                "callers": [override, temporal]}])
        row = {"assembly": "KhaozEngine.Render.Tests", "method": "N.M", "test": "N.M",
               "execution": "execution", "case_id": "case", "outcome": "Failed", "boundary": [boundary]}
        self.assertEqual("T6 S7", candidate_failures([row], "candidate")[0]["owner"])

    def test_legacy_compute_failure_is_not_evidence_that_compute_is_unavailable(self):
        for command in ("CreateTexture", "CreateResourceSet"):
            with self.subTest(command=command):
                boundary = json.dumps([{"reason": "ComputeNotImplemented", "call": command}])
                row = {"assembly": "KhaozEngine.Render.Tests", "method": "N.M", "test": "N.M",
                       "execution": "execution", "case_id": "case", "outcome": "Failed", "boundary": [boundary]}
                failures = candidate_failures([row], "candidate")
                self.assertEqual("unattributed", failures[0]["owner"])
                devices = {(row["assembly"], "case"): [
                    {"compute": False, "adapter": "Apple GPU", "deviceClass": "MTLDebugDevice"}]}
                attach_unsupported_proofs(failures, devices)
                self.assertNotIn("unsupported_proof", failures[0])


class ReceiptTests(unittest.TestCase):
    assembly = "KhaozEngine.Render.Tests"
    golden = "GoldenSnapshotTests.Golden3D_TexturedMesh"
    trace = "GoldenSnapshotShaderTraceTests.Golden3D_TexturedMeshUsesOnlyBundledShaders"
    objective_c = "MetalTwoUniformBufferGpuTests.TheSplitStageProgramNowAgreesWithTheCount_BecauseTheIndexIsAuthored"
    live = "MetalTwoUniformBufferGpuTests.TheVertexStageReadsBothOfItsUniformBuffers"
    temporal = ("TemporalFollowLinesGpuTests."
                "A_still_line_keeps_its_energy_beside_a_box_the_orthographic_camera_follows")

    def replay(self, scope, cases, *, provider="candidate", sink=True, case_devices=True, case_tier="Debug", case_type=None,
               case_sink=True, device_free=False, case_class="MTLDebugDevice", diagnostic_recording="full",
               tier="push", recorded_fault=False, provider_diagnostics=True, recording_failed=False,
               outcome="Passed", contract=None, sample_mask=1, boundary=None, shared_device=False,
               timestamps=None, skipped=(), renderer="managed"):
        provider_name, default_case_type, device_category = {
            "candidate": ("CppMetalProvider", "CppMetalDevice", "CppMetalDevice"),
            "control": ("MetalBackendProvider", "MetalGpuDevice", "MetalGpuDevice"),
        }[provider]
        proof = {"device": case_type or default_case_type, "adapter": "Apple GPU", "deviceClass": case_class,
                 "appleFamily": 8,
                 "validationClass": case_tier, "fault": None, "apiValidationRequested": True,
                 "shaderValidationRequested": tier == "deep", "captureRequested": tier == "capture"}

        def log_event(event_id, purpose, data):
            event = json.dumps({"id": event_id, "purpose": purpose, "data": data})
            return {"category": "MetalValidationLogHost", "level": "Info", "message": event}

        recorded = [log_event("host", "host", {"assembly": self.assembly, "pid": 12, "provider": provider_name})]
        with tempfile.TemporaryDirectory() as root:
            results = Path(root)
            observations = results / "observations"
            observations.mkdir()
            discovery = results / "cases.jsonl"
            log = results / "suite-output.log"
            log.write_text("" if diagnostic_recording == "empty" else "Test run completed.\n")
            host_proof = {"provider": provider_name, "validationSink": sink, "validationEvent": "host",
                          "renderer": renderer}
            (observations / f"{self.assembly}-12.host.json").write_text(json.dumps(host_proof))
            if recording_failed is not None:
                (observations / f"{self.assembly}-12.validation-status.json").write_text(
                    json.dumps({"validationEvent": "host", "writeFailed": recording_failed}))
            trx = ET.Element(TRX + "TestRun")
            records = []
            for number, (method, suffix) in enumerate(cases):
                class_name, name = method.rsplit(".", 1)
                class_name = f"KhaozEngine.Tests.Gpu.{class_name}"
                identity = f"{class_name}.{name}"
                case = identity + suffix
                case_id = str(number)
                records.append([self.assembly, identity, case, case_id])
                unit = ET.SubElement(trx, TRX + "UnitTest", id=case_id)
                ET.SubElement(unit, TRX + "TestMethod", className=class_name, name=name,
                              codeBase=str(results / f"{self.assembly}.dll"))
                result = ET.SubElement(trx, TRX + "UnitTestResult", testId=case_id, testName=case,
                                       executionId=f"execution-{number}",
                                       outcome="NotExecuted" if method in skipped else outcome)
                if method in skipped:
                    continue
                output = ET.SubElement(result, TRX + "Output")
                open_id = f"open-{0 if shared_device else number}"
                devices = [{**proof, "openEvent": open_id, "openFault": None, "sampleMask": sample_mask,
                            "timestamps": timestamps}] if case_devices and not device_free else []
                marker = {"sink": case_sink, "validationEvent": f"case-{number}", "devices": devices}
                if devices:
                    if provider_diagnostics and (not shared_device or number == 0):
                        recorded.append({"category": device_category, "level": "Info",
                                         "message": json.dumps({"purpose": "device-open",
                                                                "data": {**proof, "id": open_id}})})
                    recorded.append(log_event(marker["validationEvent"], "case", devices))
                ET.SubElement(output, TRX + "StdOut").text = (
                    "KE_METAL_TEST_HOST 12\n"
                    f"KE_METAL_CASE_EVIDENCE {json.dumps(marker)}\n"
                    + (f"KE_METAL_CONTRACT {json.dumps(contract)}\n" if contract else "")
                    + (f"KE_METAL_FAILURE {json.dumps(boundary)}\n" if boundary else ""))
            discovery.write_text("".join(json.dumps(row) + "\n" for row in records))
            ET.ElementTree(trx).write(results / "cases.trx")
            if recorded_fault:
                recorded.append({"category": "MetalDeviceLossLatch", "level": "Error", "message": "Fixture device fault"})
            if diagnostic_recording == "unlinked":
                recorded.pop()
            if diagnostic_recording != "detached":
                (observations / f"{self.assembly}-12.validation.jsonl").write_text(
                    "" if diagnostic_recording == "empty-recording" else
                    "".join(json.dumps(entry) + "\n" for entry in recorded))
            return receipt(provider, observations, results, discovery, tier, scope, None)

    def test_comparison_receipts_require_the_process_to_select_managed(self):
        for provider in ("control", "candidate"):
            for renderer in (None, "native", "managed"):
                with self.subTest(provider=provider, renderer=renderer):
                    problems = self.replay("focused", [(self.live, "")], provider=provider, renderer=renderer)["problems"]
                    self.assertEqual(renderer != "managed", "COMPARISON_RENDERER_MISMATCH" in problems)

    def test_control_only_shader_fixture_is_outside_candidate_receipts(self):
        self.assertIn("CONTROL_ONLY_CASE_ON_CANDIDATE", self.replay("focused", [(self.objective_c, "")])["problems"])

    def test_a_host_that_ignores_the_provider_choice_is_named_as_stock(self):
        wire = ("KhaozEngine.MapEditor.Tests", "KhaozEngine.Tests.MapEditTool.NativeMapCaptureWireTests."
                                               "NativeRenderWire_TransportsExactRequest")
        for provider in ("control", "candidate"):
            for assembly, stock in (("KhaozEngine.WorldMap.Gui.Tests", True), ("KhaozEngine.MapEditor.Tests", False)):
                with self.subTest(provider=provider, assembly=assembly), patch.object(ReceiptTests, "assembly", assembly):
                    result = self.replay("projects-1", [(self.live, "")], provider=provider)
                    self.assertEqual([assembly] if stock else [], result["stock_hosts"])
                    self.assertEqual(provider == "control", wire in map(tuple, result["missing"]))
                    self.assertEqual(stock or provider == "candidate", "CONTROL_ONLY_HOST_INSTRUMENTED" in result["problems"])

    def test_live_oracle_requires_its_actual_case_device(self):
        self.assertIn("METAL_CASE_DEVICE_UNPROVEN",
                      self.replay("focused", [(self.live, "")], case_devices=False)["problems"])

    def test_trial_device_cannot_certify_the_case_validation_tier(self):
        for options in ({"case_tier": "Driver"},
                        {"case_class": "MTLLegacySVDevice", "case_tier": "ShaderValidation"},
                        {"case_class": "MTLGPUDebugDevice", "case_tier": "ShaderValidation", "tier": "deep"},
                        {"case_class": "AGXG15Device"},
                        {"case_class": "MTLDebugDevice", "case_tier": "Capture", "tier": "capture"}):
            with self.subTest(options=options):
                self.assertIn("METAL_CASE_TIER_MISMATCH",
                              self.replay("focused", [(self.live, "")], **options)["problems"])

    def test_validation_tier_accepts_the_held_wrapper(self):
        for options in ({"tier": "push"}, {"tier": "deep"},
                        {"tier": "capture", "case_class": "CaptureMTLDevice", "case_tier": "Capture"}):
            with self.subTest(options=options):
                self.assertEqual([], self.replay("focused", [(self.live, "")], **options)["problems"])

    def test_msaa_failure_is_attributed_only_with_a_rendered_profile_and_incapable_device(self):
        case = ("GoldenSnapshotTests.Golden3D_HdrMsaa", "")
        profile = {"kind": "sample-profile", "requested": 4, "samples": 1}
        result = self.replay("focused", [case], outcome="Failed", contract=profile)
        self.assertEqual("T6 S4", result["case_failures"][0]["owner"])
        self.assertIsNone(result["case_failures"][0]["first_refusal"])
        self.assertIn("METAL_CASE_FAILED", result["problems"])

        for options in ({"sample_mask": 5}, {"provider_diagnostics": False}, {"case_devices": False},
                        {"contract": None}, {"contract": {**profile, "samples": 4}}):
            with self.subTest(options=options):
                kwargs = {"outcome": "Failed", "contract": profile, **options}
                result = self.replay("focused", [case], **kwargs)
                self.assertEqual("unattributed", result["case_failures"][0]["owner"])

    def test_known_control_rewrite_failure_does_not_accept_a_candidate_failure(self):
        case = ("RecordTimeUniformRewriteGpuTests.ARepeatedUniformWriteFollowsTheSelectedProvidersRecordingContract", "")
        known = {"kind": "known-failure", "issue": 2079}
        result = self.replay("focused", [case], provider="control", contract=known)
        self.assertEqual([], result["problems"])
        self.assertEqual({"KnownFailure": 1}, result["outcomes"])
        result = self.replay("focused", [case], provider="control", contract=known, case_devices=False)
        self.assertIn("METAL_KNOWN_FAILURE_UNPROVEN", result["problems"])
        result = self.replay("focused", [case], provider="control")
        self.assertEqual([], result["problems"])
        self.assertEqual([], result["known_control_failures"])

        for options in ({"provider": "candidate"}, {"provider": "control", "case_devices": False},
                        {"provider": "control", "contract": {"kind": "known-failure", "issue": 42}}):
            with self.subTest(options=options):
                kwargs = {"outcome": "Failed", "contract": known, **options}
                result = self.replay("focused", [case], **kwargs)
                self.assertIn("METAL_CASE_FAILED", result["problems"])
                self.assertEqual([], result["known_control_failures"])

        result = self.replay("focused", [case], provider="candidate", contract=known)
        self.assertIn("METAL_KNOWN_FAILURE_UNPROVEN", result["problems"])
        self.assertEqual({"Passed": 1}, result["outcomes"])
        self.assertEqual([], result["known_control_failures"])

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2079
    def test_known_control_marker_cannot_hide_a_cleanup_failure(self):
        case = ("RecordTimeUniformRewriteGpuTests.ARepeatedUniformWriteFollowsTheSelectedProvidersRecordingContract", "")
        known = {"kind": "known-failure", "issue": 2079}
        cleanup = [{"type": "KhaozEngine.Gpu.GpuDiagnosticFailureException"}]
        for outcome, boundary in (("Failed", cleanup), ("Failed", None), ("Passed", cleanup)):
            with self.subTest(outcome=outcome, boundary=boundary):
                result = self.replay("focused", [case], provider="control", outcome=outcome,
                                     contract=known, boundary=boundary)
                self.assertIn("METAL_KNOWN_FAILURE_UNPROVEN", result["problems"])
                self.assertEqual({outcome: 1}, result["outcomes"])
                self.assertEqual([], result["known_control_failures"])
                if outcome == "Failed":
                    self.assertIn("METAL_CASE_FAILED", result["problems"])
                    self.assertEqual("unattributed", result["case_failures"][0]["owner"])
                    self.assertEqual("Failed", result["case_failures"][0]["outcome"])

    def test_candidate_cannot_use_a_control_device(self):
        self.assertIn("PROVIDER_SUBSTITUTION",
                      self.replay("focused", [(self.live, "")], case_type="MetalGpuDevice")["problems"])

    def test_validation_sink_must_reach_the_host_and_case(self):
        for options in ({"sink": False}, {"case_sink": False}):
            with self.subTest(options=options):
                self.assertIn("METAL_VALIDATION_SINK_UNPROVEN",
                              self.replay("focused", [(self.live, "")], **options)["problems"])

    def test_diagnostic_recording_must_exist_beside_the_marker(self):
        for recording in ("empty", "detached", "empty-recording"):
            with self.subTest(recording=recording):
                evidence = self.replay("focused", [(self.live, "")], diagnostic_recording=recording)
                self.assertIn("METAL_VALIDATION_LOG_MISSING", evidence["problems"])

    def test_case_marker_requires_its_recorded_device_event(self):
        evidence = self.replay("focused", [(self.live, "")], diagnostic_recording="unlinked")
        self.assertIn("METAL_VALIDATION_SINK_UNPROVEN", evidence["problems"])

    def test_shared_device_admits_distinct_recorded_case_events(self):
        cases = [(self.live, ""),
                 ("FoliageShadowGpuTests.AnimatedCascadeShadowMatchesDisplacedRigidReference", "")]
        evidence = self.replay("focused", cases, shared_device=True)
        self.assertEqual([], evidence["problems"])
        self.assertEqual({"Passed": 2}, evidence["outcomes"])
        evidence = self.replay("focused", cases, shared_device=True, diagnostic_recording="unlinked")
        self.assertIn("METAL_VALIDATION_SINK_UNPROVEN", evidence["problems"])

    def test_markers_require_the_providers_own_device_open_diagnostics(self):
        for provider in ("control", "candidate"):
            with self.subTest(provider=provider):
                self.assertEqual([], self.replay("focused", [(self.live, "")], provider=provider)["problems"])
                evidence = self.replay("focused", [(self.live, "")], provider=provider, provider_diagnostics=False)
                self.assertIn("METAL_BACKEND_DIAGNOSTICS_UNPROVEN", evidence["problems"])

    def test_reported_recording_failure_invalidates_matching_events(self):
        for status, problem in ((True, "METAL_VALIDATION_RECORDING_FAILED"),
                                (None, "METAL_VALIDATION_RECORDING_UNPROVEN")):
            with self.subTest(status=status):
                evidence = self.replay("focused", [(self.live, "")], recording_failed=status)
                self.assertIn(problem, evidence["problems"])

    def test_fault_from_validation_recording_fails_the_receipt(self):
        evidence = self.replay("focused", [(self.live, "")], recorded_fault=True)
        self.assertIn("METAL_DEVICE_LOSS", evidence["problems"])

    def test_dropping_a_required_theory_row_from_both_censuses_fails(self):
        both = [(self.temporal, "(detail: Display)"), (self.temporal, "(detail: Fine)")]
        key = (self.assembly, "KhaozEngine.Tests.Gpu." + self.temporal)
        replay = self.replay("render-1", both)
        self.assertNotIn(key, map(tuple, replay["missing"]))
        missing = self.replay("render-1", both[:1])
        self.assertFalse(any(missing["census"].values()))
        self.assertIn(key, map(tuple, missing["missing"]))
        self.assertIn("REQUIRED_METAL_ORACLE_MISSING", missing["problems"])

    def test_candidate_render_shard_requires_the_named_refusal_checks(self):
        checks = [
            ("MetalCandidateRefusalTests.TimestampCapabilityAgreesWithPoolAdmission", ""),
            ("MetalCandidateRefusalTests.AConsumerDisposingTheSharedSamplersLeavesTheDeviceTheOwner", ""),
        ]
        present = self.replay("render-2", [(self.live, ""), *checks])
        missing = self.replay("render-2", [(self.live, "")])
        self.assertFalse(any(missing["census"].values()))
        self.assertEqual({(self.assembly, "KhaozEngine.Tests.Gpu." + method) for method, _ in checks},
                         set(map(tuple, missing["missing"])) - set(map(tuple, present["missing"])))

    def test_a_timestamp_skip_needs_devices_without_timestamps(self):
        timestamp = "MetalCandidateRefusalTests.TimestampTailRefusalsLeaveTheRecordingAdmitted"
        other = "MetalCandidateRefusalTests.EscapedBundleVariantKeepsItsConstructionIdentity"
        refused = {"REQUIRED_METAL_ORACLE_MISSING", "UNPROVEN_CANDIDATE_SKIP"}
        for skipped, options, expected in ((timestamp, {"timestamps": False}, set()),
                                           (timestamp, {"timestamps": True}, refused),
                                           (timestamp, {"timestamps": None}, refused),
                                           (other, {"timestamps": False}, refused)):
            with self.subTest(skipped=skipped, options=options):
                result = self.replay("focused", [(self.live, ""), (skipped, "")], skipped=[skipped], **options)
                self.assertEqual(expected, set(result["problems"]))
                self.assertEqual(["KhaozEngine.Tests.Gpu." + skipped], [row["test"] for row in result["skipped"]])

    def test_dropping_a_candidate_storage_dependency_row_fails_the_receipt(self):
        method = "BundledComputeGpuTests.DependentStorageDispatchesPreserveEarlierReadsAndWrites"
        cases = [(method, f"(source: {source}, target: {target}, expectedFirstOutput: {first}, "
                          f"expectedSecondOutput: {second})")
                 for source, target, first, second in ((1, 2, 22, 23), (2, 0, 22, 32), (2, 1, 32, 32))]
        self.assertEqual([], self.replay("focused", cases)["problems"])
        missing = self.replay("focused", cases[1:])
        self.assertFalse(any(missing["census"].values()))
        self.assertIn("REQUIRED_METAL_ORACLE_MISSING", missing["problems"])

    def test_checker_requires_the_bundled_shader_trace(self):
        self.assertNotIn("REQUIRED_METAL_ORACLE_MISSING",
                         self.replay("checker", [(self.golden, ""), (self.trace, "")])["problems"])
        self.assertIn("REQUIRED_METAL_ORACLE_MISSING",
                      self.replay("checker", [(self.golden, "")])["problems"])

    def test_receipt_distinguishes_explicit_device_free_cases(self):
        case = ("MetalSuiteSelectionTests.TestProcessCannotSelectBothProviders", "")
        result = self.replay("focused", [case], device_free=True)
        self.assertEqual([], result["problems"])
        self.assertEqual(["KhaozEngine.Tests.Gpu." + case[0]], [row["method"] for row in result["device_free_cases"]])

    def test_eligible_uniform_buffer_methods_are_listed_exactly(self):
        selection = candidate_filter("Category!=Diagnostic")
        self.assertIn("FullyQualifiedName=KhaozEngine.Tests.Gpu." + self.live, selection)
        self.assertNotIn("FullyQualifiedName~KhaozEngine.Tests.Gpu.MetalTwoUniformBufferGpuTests.", selection)


class MatrixTests(unittest.TestCase):
    def test_github_dispatch_keeps_provider_runs_separate(self):
        plan = Path(__file__).resolve().parents[1] / "gpu-test-shards.py"
        metal = {"os": "macos-26", "backend": "metal-native", "runner": "macos-26", "fullSuite": "landing"}
        vulkan = {"os": "ubuntu-latest", "backend": "vulkan-native", "runner": "ubuntu-latest",
                  "fullSuite": "scheduled"}
        for event, mode, providers in (
                ("push", "both", {"stock"}), ("workflow_dispatch", "stock", {"stock"}),
                ("workflow_dispatch", "control", {"control"}),
                ("workflow_dispatch", "candidate", {"candidate"}), ("workflow_dispatch", "both", {"control", "candidate"})):
            with self.subTest(event=event, mode=mode):
                env = {**os.environ, "METAL_IMPLEMENTATION": mode, "VULKAN_IMPLEMENTATION": "stock",
                       "BAKE": "false", "RENDER_FILTER": "", "WANT": "metal-native", "EVENT": event}
                result = subprocess.run([sys.executable, "-B", plan, "expand"], text=True, capture_output=True,
                                        input=json.dumps([metal, vulkan]), env=env, check=True)
                outputs = dict(line.split("=", 1) for line in result.stdout.splitlines())
                rows = json.loads(outputs["matrix"])["include"]
                metal_rows = [row for row in rows if row["backend"] == "metal-native"]
                self.assertEqual(providers, {row["provider"] for row in metal_rows})
                self.assertFalse(any(row["metalEvidence"] for row in rows if row["backend"] == "vulkan-native"))
                self.assertEqual("true" if "candidate" in providers else "false", outputs["metal_candidate"])
                self.assertEqual("false", outputs["candidate"])
                self.assertEqual({row["provider"] for row in metal_rows if row["metalEvidence"]}, providers - {"stock"})
                if event == "workflow_dispatch":
                    self.assertEqual({row["provider"] for row in metal_rows if row["shard"] == "projects-1"}, providers)


if __name__ == "__main__":
    unittest.main()
