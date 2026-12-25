"""Which test projects and GPU suites a change needs, and the parts a long one runs in."""

import posixpath
import re

from . import managed_steps
from .managed_steps import ORDINARY, REGISTERED
from .receipts import read_json, write_json
from .rosters import class_of
from .tools import cache_folder

RENDER = "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
VULKAN = "KhaozEngine.Gpu.Vulkan.Tests/KhaozEngine.Gpu.Vulkan.Tests.csproj"
# A suite that takes longer runs in parts of about this many seconds.
SHARD_ABOVE, SHARD = 150, 110

GPU = {"KE_NATIVE_TESTS": "1", "KE_NATIVE_RENDER_TESTS": "1", "KE_GPU_TESTS": "1"}
METAL = {**GPU, "KE_GRAPHICS_BACKEND": "metal-native", "KE_METAL_TEST_PROVIDER": "candidate", "MTL_DEBUG_LAYER": "1"}
VULKAN_SYNC = {**GPU, "KE_GRAPHICS_BACKEND": "vulkan-native", "KE_VULKAN_TEST_PROVIDER": "candidate",
               "KE_VULKAN_VALIDATION": "sync"}
CANDIDATE_LIBRARIES = {
    "KE_GPU_PARTIAL_NATIVE_LIBRARY": "khaoz_gpu_partial_fixture", "KE_GPU_WINDOW_FIXTURE_LIBRARY": "khaoz_gpu_window_fixture",
    "KE_METAL_WINDOW_FIXTURE_LIBRARY": "khaoz_gpu_window_fixture", "KE_GPU_STALE_NATIVE_LIBRARY": "khaoz_native_stale_abi_fixture",
}
GOLDENS = ("FullyQualifiedName~KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_"
           "|FullyQualifiedName~GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene"
           "|FullyQualifiedName~MaterialAnisotropyGoldenTests.Golden3D_MaterialAnisotropy")


def affected_projects(gate):
    reach = None if gate.build.configured else (lambda path: (set(), set()))
    return gate.projects.affected(gate.changed, reach or gate.reach, gate.before)


def measured(gate, name):
    """Times of this worktree, and those of others for what never ran here."""
    return {**(read_json(cache_folder() / name) or {}), **(read_json(gate.state / name) or {})}


class Suites:
    def __init__(self, gate, timings, leave_out):
        self.gate = gate
        self.timings = timings
        self.leave_out = leave_out
        self.sharded = {}

    def _projects(self):
        """The affected test projects whose native domains this build holds."""
        gate = self.gate
        selected = []
        for project in sorted(affected_projects(gate)):
            missing = gate.projects.native_domains(project) - {"core"} - set(gate.build.domains)
            if missing:
                self.leave_out(f"{project}: it can call {', '.join(sorted(missing))}, left out by --domains", by_request=True)
            else:
                selected.append(project)
        return selected

    def _tests(self, name, project, choice, environment, suite=None, **details):
        details = {key: value for key, value in {**details, "suite": suite}.items() if value}
        return managed_steps.ManagedTests(self.gate, name, project=project, filter=choice, environment=environment, **details)

    def managed(self):
        gate = self.gate
        steps = []
        for project in self._projects():
            short = posixpath.basename(project).removesuffix(".csproj").removeprefix("KhaozEngine.")
            if project in gate.projects.registered:
                steps += self._split(f"{short} native", project, REGISTERED, {"KE_NATIVE_TESTS": "1"},
                                     gate.projects.suites.get(project, "managed"), 1)
            if project not in gate.projects.registered or gate.projects.in_solution(project):
                steps += self._split(f"{short} ordinary", project, ORDINARY, {"KE_NATIVE_TESTS": None}, None, 1)
        return steps

    def gpu(self):
        gate = self.gate
        built = {"gpu", "render"} <= set(gate.build.domains)
        render, candidate = (built and any(gate.projects.compiles(project, path, gate.reach) for path in gate.changed)
                             for project in (RENDER, VULKAN))
        steps = []
        if render and gate.rid.startswith("osx-"):
            steps += self._split("Metal renderer", RENDER, gate.projects.gpu_filter("metal-native"), METAL,
                                 "metal-native-renderer", 2)
            steps.append(self._tests("Metal managed goldens", RENDER, GOLDENS, {**METAL, "KE_RENDERER": "managed"}))
            # The window classes open real windows on this desktop.
            steps.append(self._tests("Metal candidate", RENDER, "FullyQualifiedName~MetalCandidate&FullyQualifiedName!~Window",
                                     {**METAL, "KE_METAL_REQUIRED": "1"}, libraries=CANDIDATE_LIBRARIES))
        if (render or candidate) and not gate.vulkan:
            self.leave_out("Vulkan suites: this host has no Vulkan loader, driver and validation layer")
            return steps
        if render:
            steps += self._split("Vulkan renderer", RENDER, gate.projects.gpu_filter("vulkan-native"), VULKAN_SYNC,
                                 "vulkan-native-renderer", 4, vulkan=True)
            steps.append(self._tests("Vulkan managed goldens", RENDER, GOLDENS, {**VULKAN_SYNC, "KE_RENDERER": "managed"},
                                     vulkan=True))
            faults = sorted({class_of(name) for name in gate.rosters.required("managed-gpu-render-faults")})
            steps += self._split("Vulkan renderer faults", RENDER, "|".join(f"FullyQualifiedName~{name}." for name in faults),
                                 {**VULKAN_SYNC, "KE_NATIVE_RENDER_FAULT_TESTS": "1"}, "managed-gpu-render-faults", 2,
                                 vulkan=True, loader="khaoz_gpu_wait_fixture")
        if candidate:
            shared = {"vulkan": True, "libraries": CANDIDATE_LIBRARIES}
            environment = {**GPU, "KE_GRAPHICS_BACKEND": "vulkan-native", "KE_VULKAN_VALIDATION": "sync"}
            steps.append(self._tests("Vulkan candidate", VULKAN, "Category=Native&VulkanFixture!=Required", environment,
                                     "managed-gpu", **shared))
            steps.append(self._tests("Vulkan candidate waits", VULKAN, "Category=Native&VulkanFixture=Required",
                                     {**environment, "KE_VULKAN_VALIDATION": "1"}, "managed-gpu-wait",
                                     loader="khaoz_gpu_wait_fixture", **shared))
        return steps

    def _split(self, name, project, choice, environment, suite, parts, **details):
        """Run a long suite in parts by class. The last part takes every class no other part names."""
        whole = self._tests(name, project, choice, environment, suite, **details)
        saved = self.gate.state / "splits" / f"{_file_name(name)}.json"
        weighed = measured(self.gate, f"classes/{saved.name}")
        shards = read_json(saved)
        longest = max([self.timings.get(name, 0), *(self.timings.get(f"{name} {number}", 0)
                                                    for number in range(1, len(shards or ()) + 1))])
        if shards is None and parts == 1 and (longest < SHARD_ABOVE or not weighed or whole.receipt()):
            return [whole]
        if shards is None or longest >= SHARD_ABOVE and weighed and not self._shards(
                name, project, choice, environment, suite, shards, details, passed=True):
            weights = dict(weighed)
            for case in self.gate.rosters.required(suite) if suite and not weighed else ():
                weights[class_of(case)] = weights.get(class_of(case), 0) + 1
            total = (self.timings.get(name) or sum(self.timings.get(f"{name} {number}", 0) for number in range(1, len(shards or ()) + 1))
                     or sum(weighed.values()))
            shards = spread(weights, max(parts, len(shards or ()), int(total // SHARD) + 1))
            write_json(saved, shards)
            if total:
                self.timings.update((f"{name} {number}", total / len(shards)) for number in range(1, len(shards) + 1))
        steps = self._shards(name, project, choice, environment, suite, shards, details)
        if suite:
            self.sharded[name] = {"suite": suite, "steps": [step.name for step in steps]}
        return steps

    def _shards(self, name, project, choice, environment, suite, shards, details, passed=False):
        named = [other for shard in shards[:-1] for other in shard]
        steps = []
        for number, classes in enumerate(shards, 1):
            chosen = {"without": named} if number == len(shards) else {"classes": classes}
            step = self._tests(f"{name} {number}", project, choice, environment, suite, **details, **chosen)
            if not passed or step.receipt():
                steps.append(step)
        return steps


def spread(weights, count):
    """Give each class to the lightest shard, heaviest class first."""
    shards = [[0, []] for _ in range(max(1, count))]
    for name, weight in sorted(weights.items(), key=lambda entry: (-entry[1], entry[0])):
        lightest = min(shards, key=lambda shard: shard[0])
        lightest[0] += weight
        lightest[1].append(name)
    return [sorted(shard[1]) for shard in shards]


def _file_name(name):
    return re.sub(r"[^A-Za-z0-9.]+", "-", name)
