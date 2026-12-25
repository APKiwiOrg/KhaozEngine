"""Choose the steps a change needs and spread them over parts that never write one folder at the same time."""

from dataclasses import dataclass, field
import posixpath
import re

from . import fault_steps, lint_steps, managed_steps, native_steps
from .managed_steps import ORDINARY, REGISTERED
from .receipts import read_json, write_json
from .rosters import class_of
from .tree import GateError, is_compiled, matches

RENDER = "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
VULKAN = "KhaozEngine.Gpu.Vulkan.Tests/KhaozEngine.Gpu.Vulkan.Tests.csproj"
STEPS = {name: getattr(module, name) for module in (native_steps, lint_steps, managed_steps, fault_steps) for name in dir(module)
         if isinstance(getattr(module, name), type)}
GROUPS = ("native-tests", "checks", "lint", "managed", "gpu", "scripts", "guards")
TREE_GUARDS = ("dashes", "prose", "home-paths", "scratch", "file-size", "agent-instructions", "fp-control-tests")
# Seconds of steps that never ran here, and the share of a part's limit that its steps may fill.
GUESSES = {"Tidy": 5, "SignedEnums": 3, "ManagedTests": 45, "ScriptTest": 25, "RepositoryCheck": 40}
FILL = {"lint": 60, "test": 110}
SHARD_ABOVE = 150
WITHOUT_PCH = "sources without the precompiled header"
SOURCE_WORKERS = 4
SOURCE_LINE = re.compile(r"\s*(?:(?:[\w./-]+\.(?:c|cpp|h|hpp|m|mm)\s*)*\)?\s*|khaoz_add_doctest\(.*)")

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


@dataclass
class Part:
    name: str
    kind: str
    steps: list
    needs: list = field(default_factory=list)
    writes: list = field(default_factory=list)
    workers: int = 1

    def describe(self):
        return {"kind": self.kind, "needs": self.needs, "writes": self.writes, "workers": self.workers,
                "steps": [step.describe() for step in self.steps]}


@dataclass
class Plan:
    parts: list = field(default_factory=list)
    unchanged: list = field(default_factory=list)
    suites: dict = field(default_factory=dict)
    left_out: list = field(default_factory=list)
    partial: bool = False

    def leave_out(self, line, by_request=False):
        """Note what the run does not cover. A run that a caller made smaller did not pass as a whole."""
        self.left_out.append(line)
        self.partial |= by_request


def make_step(gate, description):
    return STEPS[description["type"]](gate, description["name"], **description["details"])


def native_part(gate):
    return Part("native-build", "build", [native_steps.NativeCompile(gate, "native build")], writes=[_relative(gate, gate.build.folder)])


def needs_native_build(gate):
    """Tell whether the change reaches the native library or a test project that loads it."""
    if any(native_steps.native_sources(path) or path.startswith("native/managed/") for path in gate.changed):
        return True
    return bool(gate.options.faults) or bool(affected_projects(gate))


def affected_projects(gate):
    reach = None if gate.build.configured else (lambda path: (set(), set()))
    return gate.projects.affected(gate.changed, reach or gate.reach, gate.before)


class Planner:
    """Plans everything after the native build, whose dependency log it reads."""

    def __init__(self, gate, timings=None):
        self.gate = gate
        self.timings = timings if timings is not None else read_json(gate.state / "timings.json") or {}
        self.plan = Plan()
        # Lint alone never widens, since it reads nothing but the sources its dependency log names.
        self.unplaced = sorted(path for path in gate.changed if gate.projects.unplaced(path))

    def make(self):
        steps = {}
        for group, choose in (("native-tests", self._native_tests), ("checks", self._checks), ("lint", self._lint),
                              ("managed", self._managed), ("gpu", self._gpu), ("scripts", self._scripts),
                              ("guards", self._guards)):
            chosen = choose()
            if chosen and group in self.gate.options.skip:
                self.plan.leave_out(f"{group}: {len(chosen)} steps, because of --skip {group}", by_request=True)
                chosen = []
            steps[group] = self._pending(chosen)
        faults = self._pending(self._faults())
        folder = _relative(self.gate, self.gate.build.folder)
        self._add("native-tests", "test", steps["native-tests"], writes=[folder])
        # The one check that compiles may take as long as all the others.
        slow = [step for step in steps["checks"] if step.name == WITHOUT_PCH]
        self._add("checks", "lint", [step for step in steps["checks"] if step not in slow])
        self._add("sources", "lint", slow)
        self._add_packed("lint", "lint", steps["lint"], workers=SOURCE_WORKERS)
        self._add_managed(steps["managed"], steps["gpu"], faults)
        self._add_scripts(steps["scripts"])
        self._add_packed("guards", "lint", steps["guards"])
        check_writes(self.plan.parts)
        return self.plan

    def _pending(self, steps):
        pending = []
        for step in steps:
            receipt = step.receipt()
            if receipt:
                self.plan.unchanged.append((step, receipt))
            else:
                pending.append(step)
        return pending

    def _seconds(self, step):
        return self.timings.get(step.name, GUESSES.get(type(step).__name__, 10))

    def _add(self, name, kind, steps, **options):
        if steps:
            self.plan.parts.append(Part(name, kind, steps, **options))

    def _add_packed(self, name, kind, steps, workers=1, **options):
        """Fill parts up to a share of the limit, the longest steps first."""
        bins = []
        for step in sorted(steps, key=self._seconds, reverse=True):
            seconds = self._seconds(step) / workers
            place = next((entry for entry in bins if entry[0] + seconds <= FILL[kind]), None)
            if place is None:
                bins.append(place := [0, []])
            place[0] += seconds
            place[1].append(step)
        names = []
        for number, (_, members) in enumerate(bins, 1):
            names.append(f"{name}-{number}")
            self._add(names[-1], kind, members, workers=workers, **options)
        return names

    def _native_tests(self):
        step = native_steps.NativeTests(self.gate, "native tests")
        return [step] if self._reached(step) else []

    def _reached(self, step):
        return bool(self.unplaced) or any(step.reads(path) for path in self.gate.changed)

    def _checks(self):
        gate = self.gate
        steps = [native_steps.NativeCheck(gate, name) for name in (
            "build flags", "floating point scope", "native interface", "library interface", "generated bindings")]
        if gate.fast_build:
            steps.append(native_steps.NativeCheck(gate, WITHOUT_PCH))
        steps += [native_steps.RepositoryCheck(gate, name) for name in ("doc versions", "whitespace")]
        steps = [step for step in steps if self._reached(step)]
        files = [path for path in gate.tree.files if matches(path, native_steps.FORMATTED)]
        if "native/.clang-format" not in gate.changed:
            files = [path for path in files if path in gate.changed]
        if files:
            steps.insert(0, lint_steps.Format(gate, "format", files=sorted(files)))
        return steps

    def _lint(self):
        """Every changed file through its own source or one that reads it. A final run takes all readers of a changed header."""
        gate, build = self.gate, self.gate.build
        chosen, headers = set(), set()
        known = {unit.source for unit in build.units}
        for path in sorted(gate.changed):
            if not path.startswith("native/") or path.startswith("native/managed/"):
                continue
            if path in known:
                chosen.add(path)
            elif is_compiled(path):
                headers.add(path)
                if not path.endswith((".h", ".hpp", ".inc", ".inl")) and path in gate.tree.files \
                        and not path.startswith("native/third_party/"):
                    self.plan.leave_out(f"{path}: this host does not compile it, so only a hosted run checks it")
            elif path == "native/.clang-tidy" or path.endswith((".cmake", "CMakePresets.json", "CMakeLists.txt")) \
                    and self._changes_options(path):
                folder = re.match(r"native/(src/\w+/)", path)
                chosen |= {unit.source for unit in build.units if folder is None or unit.source.startswith(f"native/{folder[1]}")
                           or unit.output.startswith(folder[1])}
        readers = {unit.source: unit for unit in build.readers(headers)}
        if gate.options.final:
            chosen |= readers.keys()
        for header in sorted(headers):
            reading = sorted(source for source, unit in readers.items() if header in build.files_read(unit))
            if reading and not chosen.intersection(reading):
                chosen.add(min(reading, key=lambda source: len(build.files_read(readers[source]))))
        if later := readers.keys() - chosen:
            self.plan.leave_out(f"lint of {len(later)} more sources that read a changed header: --final takes them")
        return [kind(gate, f"{label} {source}", source=source) for source in sorted(chosen)
                for kind, label in ((lint_steps.Tidy, "tidy"), (lint_steps.SignedEnums, "signed enums"))]

    def _changes_options(self, path):
        """A listing that only gained or lost sources or test cases leaves the options of the other sources alone."""
        now = (self.gate.root / path).read_text(encoding="utf-8") if path in self.gate.tree.files else ""
        changed = set(now.splitlines()) ^ set((self.gate.before(path) or "").splitlines())
        return not all(SOURCE_LINE.fullmatch(line) for line in changed)

    def _projects(self):
        """The affected test projects whose native domains this build holds."""
        gate = self.gate
        selected = []
        for project in sorted(affected_projects(gate)):
            missing = gate.projects.native_domains(project) - {"core"} - set(gate.build.domains)
            if missing:
                self.plan.leave_out(f"{project}: it can call {', '.join(sorted(missing))}, left out by --domains", by_request=True)
            else:
                selected.append(project)
        return selected

    def _tests(self, name, project, choice, environment, suite=None, **details):
        details = {key: value for key, value in {**details, "suite": suite}.items() if value}
        return managed_steps.ManagedTests(self.gate, name, project=project, filter=choice, environment=environment, **details)

    def _managed(self):
        gate = self.gate
        steps = []
        for project in self._projects():
            short = posixpath.basename(project).removesuffix(".csproj").removeprefix("KhaozEngine.")
            if project in gate.projects.registered:
                steps.append(self._tests(f"{short} native", project, REGISTERED, {"KE_NATIVE_TESTS": "1"},
                                         gate.projects.suites.get(project, "managed")))
            if project not in gate.projects.registered or gate.projects.in_solution(project):
                steps += self._split(f"{short} ordinary", project, ORDINARY, {"KE_NATIVE_TESTS": None}, None, 1)
        return steps

    def _gpu(self):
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
            self.plan.leave_out("Vulkan suites: this host has no Vulkan loader, driver and validation layer")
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
        measured = read_json(self.gate.state / "classes" / saved.name) or {}
        shards = read_json(saved)
        longest = max([self.timings.get(name, 0), *(self.timings.get(f"{name} {number}", 0)
                                                    for number in range(1, len(shards or ()) + 1))])
        if shards is None and suite is None and (longest < SHARD_ABOVE or not measured or whole.receipt()):
            return [whole]
        if shards is None or longest >= SHARD_ABOVE and measured and not self._shards(
                name, project, choice, environment, suite, shards, details, passed=True):
            weights = dict(measured)
            for case in self.gate.rosters.required(suite) if suite and not measured else ():
                weights[class_of(case)] = weights.get(class_of(case), 0) + 1
            total = self.timings.get(name) or sum(self.timings.get(f"{name} {number}", 0)
                                                  for number in range(1, len(shards or ()) + 1))
            shards = spread(weights, max(parts, len(shards or ()), int(total // FILL["test"]) + 1))
            write_json(saved, shards)
        steps = self._shards(name, project, choice, environment, suite, shards, details)
        if suite:
            self.plan.suites[name] = {"suite": suite, "steps": [step.name for step in steps]}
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

    def _faults(self):
        gate = self.gate
        steps = []
        for path in gate.options.faults:
            if fault_steps.TOOL in gate.tree.files:
                steps += fault_steps.fault_steps(gate, path)
            else:
                self.plan.leave_out(f"{path}: this tree has no {fault_steps.TOOL}", by_request=True)
        return steps

    def _add_managed(self, managed, gpu, faults):
        gate = self.gate
        faulted = {project for step in faults for project in step.details["projects"]}
        projects = sorted({step.details["project"] for step in managed + gpu} | faulted)
        for project in faulted:
            gate.outputs.require_newer(project)
        needs = []
        if any(gate.outputs.state(project) != "current" for project in projects):
            members = {member for project in projects for member in gate.projects.closure(project)}
            build = managed_steps.ManagedBuild(gate, "managed build", projects=projects)
            self._add("managed-build", "build", [build], writes=_build_folders(members))
            needs = ["managed-build"]
        self._add_packed("managed", "test", managed, needs=needs)
        self._add_packed("gpu", "test", gpu, needs=needs)
        for number, step in enumerate(faults, 1):
            self._add(f"faults-{number}", "break", [step], needs=needs if step.details["projects"] else [])

    def _scripts(self):
        gate = self.gate
        steps = []
        for path in gate.references.tests if self.unplaced else sorted(gate.references.affected(gate.changed)):
            if reason := gate.references.elsewhere.get(path):
                self.plan.leave_out(f"{path}: {reason}")
            else:
                steps.append(native_steps.ScriptTest(gate, path))
        return steps

    def _add_scripts(self, steps):
        """A script test that names dotnet may build a project in place, so it waits for all that read such output."""
        apart = [step for step in steps if "dotnet" in self.gate.references.texts.get(step.name, "")]
        self._add_packed("scripts", "test", [step for step in steps if step not in apart])
        busy = [part.name for part in self.plan.parts if part.name.startswith(("managed", "gpu"))]
        writes = _build_folders(self.gate.projects.graph)
        for name in self._add_packed("dotnet-scripts", "test", apart, writes=writes):
            part = next(part for part in self.plan.parts if part.name == name)
            part.needs = list(busy)
            busy = [name]

    def _guards(self):
        if not self.gate.options.final:
            return []
        return [native_steps.RepositoryCheck(self.gate, name) for name in TREE_GUARDS]


def spread(weights, count):
    """Give each class to the lightest shard, heaviest class first."""
    shards = [[0, []] for _ in range(max(1, count))]
    for name, weight in sorted(weights.items(), key=lambda entry: (-entry[1], entry[0])):
        lightest = min(shards, key=lambda shard: shard[0])
        lightest[0] += weight
        lightest[1].append(name)
    return [sorted(shard[1]) for shard in shards]


def check_writes(parts):
    """Refuse a plan in which two parts that may run together write one folder."""
    needs = {part.name: set(part.needs) for part in parts}

    def waits_for(name):
        found, pending = set(), list(needs[name])
        while pending:
            other = pending.pop()
            if other not in found:
                found.add(other)
                pending.extend(needs[other])
        return found

    for index, part in enumerate(parts):
        for other in parts[index + 1:]:
            if part.name in waits_for(other.name) or other.name in waits_for(part.name):
                continue
            for mine in part.writes:
                for theirs in other.writes:
                    if mine == theirs or mine.startswith(f"{theirs}/") or theirs.startswith(f"{mine}/"):
                        raise GateError(f"{part.name} and {other.name} could write {mine} at the same time")


def _build_folders(projects):
    return sorted({f"{posixpath.dirname(project)}/{folder}" for project in projects for folder in ("bin", "obj")})


def _file_name(name):
    return re.sub(r"[^A-Za-z0-9.]+", "-", name)


def _relative(gate, folder):
    return folder.relative_to(gate.root).as_posix()
