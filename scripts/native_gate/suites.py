"""The test steps of a project, in parts where one takes too long, and the GPU suites."""

import posixpath
import re
import runpy

from .managed_steps import ORDINARY, REGISTERED, ManagedTests
from .receipts import read_json, write_json
from .tools import cache_folder

RENDER = "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
VULKAN = "KhaozEngine.Gpu.Vulkan.Tests/KhaozEngine.Gpu.Vulkan.Tests.csproj"
FAULT_PARTS = "native/scripts/native_gpu_fault_parts.py"
# A suite that takes longer runs in parts of about this many seconds.
SPLIT_ABOVE, SPLIT = 150, 100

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


def measured(name):
    """Times that any worktree of this machine took."""
    return read_json(cache_folder() / name) or {}


class Suites:
    def __init__(self, gate, timings):
        self.gate = gate
        self.timings = timings
        # What runs in parts: the names of its steps and what to hold all their results against.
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
        """The renderer faults in Product CI's parts, held together against their whole roster."""
        plan = runpy.run_path(str(self.gate.root / FAULT_PARTS))
        name = "Vulkan renderer faults"
        expected = self.gate.rosters.expected(name, "managed-gpu-render-faults")
        absent = [f"FullyQualifiedName!={test}" for test in expected.get("absent", ())]
        steps = [ManagedTests(self.gate, f"{name} {part}", projects=[RENDER], expected=expected, part=part, vulkan=True,
                              loader="khaoz_gpu_wait_fixture", filter="&".join([plan["fault_filter"](part), *absent]),
                              environment={**VULKAN_SYNC, "KE_NATIVE_RENDER_FAULT_TESTS": "1"})
                 for part in plan["FAULT_PARTS"]]
        self.divided[name] = {"expected": expected, "steps": [step.name for step in steps]}
        return steps

    def _steps(self, name, project, choice, environment, suite=None, **details):
        """One step, or one for each part of a long suite. The last part takes every class no other part names."""
        expected = self.gate.rosters.expected(name, suite)
        choice = "&".join([f"({choice})", *(f"FullyQualifiedName!={test}" for test in expected.get("absent", ()))])
        details |= {"projects": [project], "filter": choice, "environment": environment, "expected": expected}
        parts = self._parts(name)
        if len(parts) < 2:
            return [ManagedTests(self.gate, name, **details)]
        named = [other for part in parts[:-1] for other in part]
        steps = [ManagedTests(self.gate, f"{name} {number}", **details, classes=classes) for number, classes in enumerate(parts[:-1], 1)]
        steps.append(ManagedTests(self.gate, f"{name} {len(parts)}", **details, without=named))
        self.divided[name] = {"expected": expected, "steps": [step.name for step in steps]}
        return steps

    def _parts(self, name):
        """The classes of each part. They stay as they are once chosen, since a receipt is for one choice."""
        file = f"{re.sub(r'[^A-Za-z0-9.]+', '-', name)}.json"
        saved = self.gate.state / "splits" / file
        if (parts := read_json(saved)) is None:
            weights = measured(f"classes/{file}")
            total = self.timings.get(name) or sum(seconds for step, seconds in self.timings.items() if step.rstrip("0123456789") == f"{name} ")
            if total <= SPLIT_ABOVE or not weights:
                return []
            parts = spread(weights, int(total // SPLIT) + 1)
            write_json(saved, parts)
        return parts


def spread(weights, count):
    """Give each class to the lightest part, heaviest class first."""
    parts = [[0, []] for _ in range(count)]
    for name, weight in sorted(weights.items(), key=lambda entry: (-entry[1], entry[0])):
        lightest = min(parts, key=lambda part: part[0])
        lightest[0] += weight
        lightest[1].append(name)
    return [sorted(part[1]) for part in parts]
