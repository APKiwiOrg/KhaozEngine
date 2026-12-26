"""Which test projects and GPU suites a change needs, and the parts a long one runs in."""

import functools
import posixpath
import re

from . import managed_steps
from .managed_steps import ORDINARY, REGISTERED
from .native_build import native_only
from .receipts import read_json, write_json
from .rosters import class_of
from .tools import cache_folder

# The list of registered native test projects and the script that reads it.
REGISTRY = {"native/ci/managed-tests.txt", "native/scripts/run-managed-tests.py"}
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


def measured(gate, name):
    """Times of this worktree, and those of others for what never ran here."""
    return {**(read_json(cache_folder() / name) or {}), **(read_json(gate.state / name) or {})}


class Suites:
    """The managed, GPU and compile steps of a plan. A wide plan takes all of them."""

    def __init__(self, gate, timings, notes, wide):
        self.gate = gate
        self.timings = timings
        self.notes = notes
        self.wide = wide
        self.sharded = {}

    @functools.cached_property
    def reached(self):
        """The projects the change can affect, tests or not."""
        gate = self.gate
        if self.wide:
            return set(gate.projects.graph)
        return set().union(*(gate.reached(path) for path in gate.changed))

    def _names_script(self, *scripts):
        """Tell whether the branch changed one of the scripts or what they use."""
        return any(not self.gate.changed.isdisjoint(self.gate.references.closure(script)) for script in scripts)

    def _missing(self, project):
        """The native domains a project can call and --domains left out."""
        needed = self.gate.projects.native_domains(project) - {"core"}
        return needed - set(self.gate.build.domains) if needed else set()

    def _tests(self, name, project, choice, environment, suite=None, **details):
        details = {key: value for key, value in {**details, "suite": suite}.items() if value}
        return managed_steps.ManagedTests(self.gate, name, project=project, filter=choice, environment=environment, **details)

    def managed(self):
        gate = self.gate
        steps = []
        registry = not gate.changed.isdisjoint(REGISTRY)
        for project in gate.projects.tests:
            registered = project in gate.projects.registered
            suite = gate.projects.suites.get(project, "managed")
            native = registered and (registry or project in self.reached or gate.rosters.changed(suite))
            ordinary = project in self.reached and (not registered or gate.projects.in_solution(project))
            if (native or ordinary) and (missing := self._missing(project)):
                self.notes.partial.append(f"{project}: --domains left out {', '.join(sorted(missing))}, which it can call")
                continue
            short = posixpath.basename(project).removesuffix(".csproj").removeprefix("KhaozEngine.")
            if native:
                steps += self._split(f"{short} native", project, REGISTERED, {"KE_NATIVE_TESTS": "1"}, suite, 1)
            if ordinary:
                steps += self._split(f"{short} ordinary", project, ORDINARY, {"KE_NATIVE_TESTS": None}, None, 1)
        return steps

    def compile(self, tested):
        """Compile what the change reaches and no test step builds. The projects outside the solution go one by one."""
        gate = self.gate
        built = set().union(*(gate.projects.closure(project) for project in tested))
        rest = sorted(self.reached - built)
        inside = [project for project in rest if gate.projects.in_solution(project)]
        outside = [project for project in rest if not gate.projects.in_solution(project)]
        if not gate.options.final:
            changed = {gate.projects.owner(path) for path in gate.changed if not native_only(path)}
            later = [project for project in outside if project not in changed]
            outside = [project for project in outside if project in changed]
            if later:
                self.notes.later.append(f"{len(later)} projects outside the solution use changed code")
        steps = [managed_steps.Compile(gate, "compile", projects=inside)] if inside else []
        return steps + [managed_steps.Compile(gate, f"compile {project}", projects=[project]) for project in outside]

    def gpu(self):
        gate = self.gate
        steps = []

        def runs(project, *suites):
            return (project in self.reached or any(map(gate.rosters.changed, suites))
                    or bool(suites) and self._names_script("scripts/gpu-test-shards.py"))

        chosen = {suite: runs(project, suite) for project, suite in (
            (RENDER, "metal-native-renderer"), (RENDER, "vulkan-native-renderer"), (RENDER, "managed-gpu-render-faults"),
            (VULKAN, "managed-gpu"), (VULKAN, "managed-gpu-wait"))}
        plain = runs(RENDER)
        if not (plain or any(chosen.values())):
            return steps
        if missing := {"gpu", "render"} - set(gate.build.domains):
            self.notes.partial.append(f"GPU suites: --domains left out {', '.join(sorted(missing))}")
            return steps
        if gate.rid.startswith("osx-"):
            if chosen["metal-native-renderer"]:
                steps += self._split("Metal renderer", RENDER, gate.projects.gpu_filter("metal-native"), METAL,
                                     "metal-native-renderer", 2)
            if plain:
                steps.append(self._tests("Metal managed goldens", RENDER, GOLDENS, {**METAL, "KE_RENDERER": "managed"}))
                # The window classes open real windows on this desktop.
                steps.append(self._tests("Metal candidate", RENDER, "FullyQualifiedName~MetalCandidate&FullyQualifiedName!~Window",
                                         {**METAL, "KE_METAL_REQUIRED": "1"}, libraries=CANDIDATE_LIBRARIES))
        elif plain or chosen["metal-native-renderer"]:
            self.notes.hosted.append("Metal suites: they need a Mac")
        if not gate.vulkan:
            if plain or any(suite != "metal-native-renderer" for suite, wanted in chosen.items() if wanted):
                self.notes.partial.append("Vulkan suites: this host has no Vulkan loader, driver and validation layer")
            return steps
        if chosen["vulkan-native-renderer"]:
            steps += self._split("Vulkan renderer", RENDER, gate.projects.gpu_filter("vulkan-native"), VULKAN_SYNC,
                                 "vulkan-native-renderer", 4, vulkan=True)
        if plain:
            steps.append(self._tests("Vulkan managed goldens", RENDER, GOLDENS, {**VULKAN_SYNC, "KE_RENDERER": "managed"},
                                     vulkan=True))
        if chosen["managed-gpu-render-faults"]:
            faults = sorted({class_of(name) for name in gate.rosters.required("managed-gpu-render-faults")})
            steps += self._split("Vulkan renderer faults", RENDER, "|".join(f"FullyQualifiedName~{name}." for name in faults),
                                 {**VULKAN_SYNC, "KE_NATIVE_RENDER_FAULT_TESTS": "1"}, "managed-gpu-render-faults", 2,
                                 vulkan=True, loader="khaoz_gpu_wait_fixture")
        shared = {"vulkan": True, "libraries": CANDIDATE_LIBRARIES}
        environment = {**GPU, "KE_GRAPHICS_BACKEND": "vulkan-native", "KE_VULKAN_VALIDATION": "sync"}
        if chosen["managed-gpu"]:
            steps.append(self._tests("Vulkan candidate", VULKAN, "Category=Native&VulkanFixture!=Required", environment,
                                     "managed-gpu", **shared))
        if chosen["managed-gpu-wait"]:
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
