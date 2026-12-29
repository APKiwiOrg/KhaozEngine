"""The test steps of a project, in parts where one takes too long, and the GPU suites."""

import posixpath
import runpy

from .managed_steps import ORDINARY, REGISTERED, ManagedTests, ScriptTests
from .timings import CLASS_BUDGET, TEST_STARTUP, class_file, class_parts, measured

RENDER = "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
VULKAN = "KhaozEngine.Gpu.Vulkan.Tests/KhaozEngine.Gpu.Vulkan.Tests.csproj"
FAULT_PARTS = "native/scripts/native_gpu_fault_parts.py"

GPU = {"KE_NATIVE_TESTS": "1", "KE_NATIVE_RENDER_TESTS": "1", "KE_GPU_TESTS": "1"}
METAL = {**GPU, "KE_GRAPHICS_BACKEND": "metal-native", "KE_METAL_TEST_PROVIDER": "candidate", "MTL_DEBUG_LAYER": "1"}
VULKAN_CANDIDATE = {**GPU, "KE_GRAPHICS_BACKEND": "vulkan-native", "KE_VULKAN_VALIDATION": "sync"}
VULKAN_SYNC = {**VULKAN_CANDIDATE, "KE_VULKAN_TEST_PROVIDER": "candidate"}
CANDIDATE_LIBRARIES = {
    "KE_GPU_PARTIAL_NATIVE_LIBRARY": "khaoz_gpu_partial_fixture", "KE_GPU_WINDOW_FIXTURE_LIBRARY": "khaoz_gpu_window_fixture",
    "KE_METAL_WINDOW_FIXTURE_LIBRARY": "khaoz_gpu_window_fixture", "KE_GPU_STALE_NATIVE_LIBRARY": "khaoz_native_stale_abi_fixture",
}
GOLDENS = ("FullyQualifiedName~KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_"
           "|FullyQualifiedName~GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene"
           "|FullyQualifiedName~MaterialAnisotropyGoldenTests.Golden3D_MaterialAnisotropy")


class Suites:
    def __init__(self, gate):
        self.gate = gate
        self.divided = {}

    def tests(self, project):
        """The native tests of a registered project and the ordinary ones of a project in the solution."""
        projects, steps = self.gate.projects, []
        short = posixpath.basename(project).removesuffix(".csproj").removeprefix("KhaozEngine.")
        if project in projects.registered:
            steps += self._steps(f"{short} native", project, REGISTERED, {"KE_NATIVE_TESTS": "1"}, projects.suites.get(project, "managed"))
        if project not in projects.registered or projects.in_solution(project):
            steps += self._steps(f"{short} ordinary", project, ORDINARY, {"KE_NATIVE_TESTS": None})
        return steps

    def script_tests(self, project, classes, inputs):
        """Divide an explicit class selection, giving each unmeasured class a part of its own."""
        name = f"{posixpath.basename(project).removesuffix('.csproj')} scripts"
        timings = measured(f"classes/{class_file(name)}")
        weights = {class_name: timings.get(ScriptTests.normalized_owner(class_name), CLASS_BUDGET) for class_name in classes}
        parts = [sorted(weights.keys() & part) for part in map(set, class_parts(name, weights))]
        parts = [part for part in parts if part]
        for number, part in enumerate(parts, 1):
            label = name if len(parts) == 1 else f"{name} {number}"
            step = ScriptTests(self.gate, label, projects=[project], selected_classes=part, inputs=inputs,
                               environment={"KE_NATIVE_TESTS": None, "KE_RENDERER_PERF_UNIT": None}, expected={})
            step.estimated_seconds = TEST_STARTUP + sum(weights[class_name] for class_name in part)
            yield step

    def metal(self):
        # A test of the C++ backend says so with its attribute, and its file is named after its class. Some hold Vulkan tests too.
        texts = self.gate.tree.texts([path for path in self.gate.tree.files if path.startswith(f"{posixpath.dirname(RENDER)}/")
                                      and path.endswith(".cs")])
        candidate = sorted({posixpath.basename(path).partition(".")[0] for path, text in texts.items() if "[MetalCandidate" in text})
        return [
            *self._steps("Metal renderer", RENDER, self.gate.projects.gpu_filter("metal-native"), METAL, "metal-native-renderer"),
            *self._steps("Metal managed goldens", RENDER, GOLDENS, {**METAL, "KE_RENDERER": "managed"}),
            *self._steps("Metal candidate", RENDER, f"({'|'.join(f'FullyQualifiedName~.{name}.' for name in candidate)})&FullyQualifiedName!~Vulkan",
                         {**METAL, "KE_METAL_REQUIRED": "1"}, libraries=CANDIDATE_LIBRARIES)]

    def vulkan(self):
        candidate = {"vulkan": True, "libraries": CANDIDATE_LIBRARIES}
        return [
            *self._steps("Vulkan renderer", RENDER, self.gate.projects.gpu_filter("vulkan-native"), VULKAN_SYNC,
                         "vulkan-native-renderer", vulkan=True),
            *self._steps("Vulkan managed goldens", RENDER, GOLDENS, {**VULKAN_SYNC, "KE_RENDERER": "managed"}, vulkan=True),
            *self._faults(),
            *self._steps("Vulkan candidate", VULKAN, "Category=Native&VulkanFixture!=Required", VULKAN_CANDIDATE, "managed-gpu",
                         **candidate),
            *self._steps("Vulkan candidate waits", VULKAN, "Category=Native&VulkanFixture=Required",
                         {**VULKAN_CANDIDATE, "KE_VULKAN_VALIDATION": "1"}, "managed-gpu-wait", loader="khaoz_gpu_wait_fixture",
                         **candidate)]

    def _faults(self):
        """Subdivide Product CI's filters and hold all results against one roster."""
        plan = runpy.run_path(str(self.gate.root / FAULT_PARTS))
        name = "Vulkan renderer faults"
        expected = self.gate.rosters.expected(name, "managed-gpu-render-faults")
        absent = [f"FullyQualifiedName!={test}" for test in expected.get("absent", ())]
        steps = []
        parts = list(plan["FAULT_PARTS"])
        for part in parts:
            scope = f"{name} {part}"
            details = {"projects": [RENDER], "expected": expected, "part": part, "timing_group": scope, "vulkan": True,
                       "loader": "khaoz_gpu_wait_fixture", "filter": "&".join([plan["fault_filter"](part), *absent]),
                       "environment": {**VULKAN_SYNC, "KE_NATIVE_RENDER_FAULT_TESTS": "1"}}
            # The old cache kept the last sample of each class. Use it for the remainder until its own timings arrive.
            steps.extend(self._class_steps(scope, details, legacy=name if part == parts[-1] else None))
        self.divided[name] = {"expected": expected, "steps": [step.name for step in steps]}
        return steps

    def _steps(self, name, project, choice, environment, suite=None, **details):
        expected = self.gate.rosters.expected(name, suite)
        choice = "&".join([f"({choice})", *(f"FullyQualifiedName!={test}" for test in expected.get("absent", ()))])
        details |= {"projects": [project], "filter": choice, "environment": environment, "expected": expected}
        steps = self._class_steps(name, details)
        if len(steps) > 1:
            self.divided[name] = {"expected": expected, "steps": [step.name for step in steps]}
        return steps

    def _class_steps(self, name, details, legacy=None):
        weights = measured(f"classes/{class_file(name)}")
        if not weights and legacy:
            weights = measured(f"classes/{class_file(legacy)}")
        parts = class_parts(name, weights)
        if len(parts) < 2:
            steps = [ManagedTests(self.gate, name, **details)]
        else:
            named = [other for part in parts[:-1] for other in part]
            steps = [ManagedTests(self.gate, f"{name} {number}", **details, classes=classes)
                     for number, classes in enumerate(parts[:-1], 1)]
            steps.append(ManagedTests(self.gate, f"{name} {len(parts)}", **details, without=named))
        if weights:
            for step, classes in zip(steps, parts):
                step.estimated_seconds = TEST_STARTUP + sum(weights.get(name, 0) for name in classes)
        return steps
