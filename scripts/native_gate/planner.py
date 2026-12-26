"""Choose the steps of a run and spread them over parts that never write one folder at the same time."""

from dataclasses import dataclass, field
import posixpath

from . import lint_steps, managed_steps, native_steps
from .gate import NATIVE
from .projects import INTEROP
from .suites import RENDER, VULKAN, Suites, measured
from .tree import GateError, is_compiled, matches

STEPS = {name: getattr(module, name) for module in (native_steps, lint_steps, managed_steps) for name in dir(module)
         if isinstance(getattr(module, name), type)}
GROUPS = ("native-tests", "checks", "lint", "managed", "gpu", "scripts", "guards")
TREE_GUARDS = ("dashes", "prose", "home-paths", "scratch", "file-size", "agent-instructions", "fp-control-tests")
# Script tests that need arguments or a built suite, which Product CI gives them.
ELSEWHERE = ("scripts/tests/ci-product-build.test.py", "scripts/tests/vulkan-suite-census.test.sh",
             "scripts/tests/water-prism-census-build.test.py")
# Per file allowances of the repository's guards. A changed one names a file that the branch changed as well.
BASELINES = (".filesize-baseline", ".testhealth-baseline")
# Almost no managed test plays a sound, and all of them take over an hour.
AUDIO = ("KhaozEngine.Audio.Tests/", "KhaozEngine.Native.Tests/", "KhaozEngine.Showcase.Tests/")
# A change in these folders rarely shows in the GPU suites, which take half an hour.
WITHOUT_GPU = ("native/src/audio/", "native/src/physics/", "native/src/worlddata/")
# Seconds of steps that never ran here, and the share of a part's limit that its steps may fill.
GUESSES = {"Tidy": 13, "ManagedTests": 45, "ScriptTest": 25, "RepositoryCheck": 40}
FILL = {"lint": 60, "test": 110}
# The most a job runner should give one part of tests.
TEST_LIMIT = 180
SOURCE_WORKERS = 4
# The most projects that one part compiles from nothing.
BATCH = 60


@dataclass
class Part:
    name: str
    kind: str
    steps: list
    needs: list = field(default_factory=list)
    writes: list = field(default_factory=list)
    reads: list = field(default_factory=list)
    workers: int = 1

    def describe(self):
        return {"steps": [step.describe() for step in self.steps], "workers": self.workers}


@dataclass
class Notes:
    """What a run does not cover."""

    partial: list = field(default_factory=list)  # The change needs it and this run leaves it out.
    later: list = field(default_factory=list)  # A working run leaves it to --final.
    hosted: list = field(default_factory=list)  # No run of the gate ever does it.


@dataclass
class Plan:
    parts: list = field(default_factory=list)
    unchanged: list = field(default_factory=list)
    suites: dict = field(default_factory=dict)
    notes: Notes = field(default_factory=Notes)


def make_step(gate, description):
    return STEPS[description["type"]](gate, description["name"], **description["details"])


def native_part(gate):
    return Part("native-build", "build", [native_steps.NativeCompile(gate, "native build")])


class Planner:
    """Plans everything but the native build.

    A final run takes every step this host can run. It leaves out whole areas, by their folders alone. A working run
    follows the project graph and the names of files, and can miss a test.
    """

    def __init__(self, gate):
        self.gate = gate
        self.final = gate.options.final
        self.timings = measured(gate, "timings.json")
        self.plan = Plan()
        self.changed = {path for path in gate.changed if not gate.is_prose(path)}
        self.native = any(path.startswith(NATIVE) for path in self.changed)
        graph = set(gate.projects.graph) if self.changed else set()
        self.reached = graph if self.final else set().union(*map(self._reached, self.changed))
        self.needs_build = self.native or bool(self.reached)

    def _reached(self, path):
        """The projects a change can affect."""
        gate, projects = self.gate, self.gate.projects
        if owner := projects.owner(path):
            return projects.users(owner)
        if path.startswith("native/"):
            names = AUDIO if path.startswith("native/src/audio/") else ""
            return {project for project in (*projects.tests, VULKAN) if gate.reaches_managed(path) and project.startswith(names)
                    and INTEROP in projects.closure(project)}
        return set() if path in BASELINES or gate.is_tooling(path) else set(projects.graph)

    def make(self):
        suites = Suites(self.gate, self.timings)
        groups = {
            "native-tests": self._native_tests(), "checks": self._checks(), "lint": self._lint(),
            "managed": [step for project in self.gate.projects.tests if project in self.reached for step in suites.tests(project)],
            "gpu": self._gpu(suites), "scripts": self._scripts(), "guards": self._guards()}
        compiled = self.reached.difference(*(self.gate.projects.closure(project) for step in groups["managed"] + groups["gpu"]
                                             for project in step.details["projects"]))
        for group in self.gate.options.skip:
            if groups[group]:
                self.plan.notes.partial.append(f"{group}: {len(groups[group])} steps, because of --skip {group}")
                groups[group] = []
        if "managed" in self.gate.options.skip:
            compiled = set()
        groups = {group: self._pending(steps) for group, steps in groups.items()}
        folder = self.gate.build_folder.folder.relative_to(self.gate.root).as_posix()
        self._add("native-tests", "test", groups["native-tests"], writes=[folder])
        self._add("checks", "lint", groups["checks"])
        self._add_packed("lint", "lint", groups["lint"], workers=SOURCE_WORKERS)
        self._add_managed(groups["managed"], groups["gpu"], compiled)
        self._add_scripts(groups["scripts"])
        self._add_packed("guards", "lint", groups["guards"])
        self.plan.suites = suites.divided
        check_writes(self.plan.parts)
        return self.plan

    def _native_tests(self):
        if self.native and not self.gate.vulkan:
            self.plan.notes.partial.append("native tests with a GPU driver: this host has no Vulkan loader, driver and layer")
        return [native_steps.NativeTests(self.gate, "native tests")] if self.native else []

    def _checks(self):
        gate = self.gate
        steps = [native_steps.RepositoryCheck(gate, name) for name in ("doc versions", "whitespace")]
        if self.native:
            files = [path for path in gate.tree.files if matches(path, native_steps.FORMATTED) and (self.final or path in self.changed)]
            steps += [native_steps.NativeCheck(gate, name) for name in native_steps.NativeCheck.NAMES]
            steps += [lint_steps.Format(gate, "format", files=sorted(files))] if files else []
        return steps

    def _guards(self):
        if self.final:
            return [native_steps.RepositoryCheck(self.gate, name) for name in TREE_GUARDS]
        self.plan.notes.later.append(f"guards over the whole tree: {', '.join(TREE_GUARDS)}")
        return []

    def _lint(self):
        """Every source in a final run. A working run takes each changed one, and for a changed header one that reads it."""
        gate, notes = self.gate, self.plan.notes
        if not self.native:
            return []
        units, chosen, readers = gate.build.units, set(), set()
        for path in sorted(self.changed & gate.tree.files.keys()):
            if path in units:
                chosen.add(path)
            elif path.startswith("native/") and is_compiled(path) and not path.startswith("native/third_party/"):
                if reading := gate.build.readers(path):
                    readers.update(reading)
                    chosen.add(reading[0])
                else:
                    notes.hosted.append(f"{path}: no source that this host compiles reads it")
        if self.final:
            chosen = units
        elif readers - chosen:
            notes.later.append(f"lint of {len(readers - chosen)} more sources that read a changed header")
        return [lint_steps.Tidy(gate, f"tidy {source}", source=source) for source in sorted(chosen)]

    def _gpu(self, suites):
        steps, partial = [], self.plan.notes.partial
        if not {RENDER, VULKAN} & self.reached:
            return []
        if not self.final and all(path.startswith(WITHOUT_GPU) for path in self.changed if self._reached(path)):
            self.plan.notes.later.append(f"GPU suites after a change in {', '.join(WITHOUT_GPU)} alone")
            return []
        if RENDER in self.reached:
            if self.gate.rid.startswith("osx-"):
                steps += suites.metal()
            else:
                partial.append("Metal suites: this host is no Mac")
        if self.gate.vulkan:
            steps += [step for step in suites.vulkan() if self.reached.issuperset(step.details["projects"])]
        else:
            partial.append("Vulkan suites: this host has no Vulkan loader, driver and validation layer")
        return steps

    def _scripts(self):
        """Every script test, or in a working run those whose text names a changed file."""
        gate, notes = self.gate, self.plan.notes
        tests = [path for path in sorted(gate.tree.files) if path.startswith("scripts/tests/") and path.endswith((".test.py", ".test.sh"))
                 or path.startswith("native/scripts/test_") and path.endswith(".py")]
        if not self.final:
            texts = gate.tree.texts(tests)
            names = {posixpath.basename(path).removesuffix(".py") for path in self.changed if gate.is_tooling(path)}
            tests = [path for path in tests if path in self.changed or any(name in texts[path] for name in names)]
        chosen = []
        for path in tests if self.changed else ():
            if path in ELSEWHERE:
                notes.hosted.append(f"{path}: Product CI gives it what it needs")
            elif not self.final and self.timings.get(path, 0) > TEST_LIMIT:
                notes.later.append(f"{path}, which took {self.timings[path]:.0f} s")
            else:
                chosen.append(native_steps.ScriptTest(gate, path))
        return chosen

    def _pending(self, steps):
        pending = []
        for step in steps:
            if receipt := step.receipt():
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
        parts = [Part(f"{name}-{number}", kind, members, workers=workers, **options) for number, (_, members) in enumerate(bins, 1)]
        self.plan.parts += parts
        return parts

    def _add_managed(self, managed, gpu, compiled):
        """Build what the tests need, then what is only compiled, dependencies first, and then test."""
        projects = self.gate.projects
        tests = {project for step in managed + gpu for project in step.details["projects"]}
        builds = []
        for name, chosen in (("build", set().union(*map(projects.closure, tests))), ("compile", compiled)):
            members = sorted(chosen, key=lambda project: (len(projects.closure(project)), project))
            for number, start in enumerate(range(0, len(members), BATCH), 1):
                batch = members[start:start + BATCH]
                builds.append(managed_steps.ManagedBuild(self.gate, f"managed {name} {number}", projects=batch,
                                                         tests=sorted(tests.intersection(batch))))
        needs = []
        for step in self._pending(builds):
            name = step.name.replace(" ", "-")
            self._add(name, "build", [step], needs=needs, writes=self._build_folders(step.details["projects"]))
            needs = [name]
        for part in self._add_packed("managed", "test", managed, needs=needs) + self._add_packed("gpu", "test", gpu, needs=needs):
            part.reads = [f"{posixpath.dirname(project)}/bin" for step in part.steps for project in step.details["projects"]]
        if names := [posixpath.basename(project) for project in sorted(compiled) if projects.is_test(project)]:
            self.plan.notes.hosted.append(f"tests of projects that the gate only compiles: {', '.join(names)}")

    def _build_folders(self, projects):
        members = set().union(*map(self.gate.projects.closure, projects))
        return sorted(f"{posixpath.dirname(project)}/{folder}" for project in members for folder in ("bin", "obj"))

    def _add_scripts(self, steps):
        """A script test that names dotnet may build a project in place, so it has the build folders to itself."""
        texts = self.gate.tree.texts([step.name for step in steps])
        apart = [step for step in steps if "dotnet" in texts[step.name]]
        self._add_packed("scripts", "test", [step for step in steps if step not in apart])
        before = [part.name for part in self.plan.parts if part.name.startswith(("managed", "gpu"))]
        for part in self._add_packed("dotnet-scripts", "test", apart, writes=self._build_folders(self.gate.projects.graph)):
            part.needs = before
            before = [part.name]


def check_writes(parts):
    """Refuse a plan in which a part could write a folder while another one reads or writes it."""
    needs = {part.name: set(part.needs) for part in parts}

    def waits_for(name):
        found, pending = set(), list(needs[name])
        while pending:
            other = pending.pop()
            if other not in found:
                found.add(other)
                pending.extend(needs[other])
        return found

    waits = {name: waits_for(name) for name in needs}
    for part in parts:
        for other in parts:
            if part is other or part.name in waits[other.name] or other.name in waits[part.name]:
                continue
            for mine in part.writes:
                for theirs in other.writes + other.reads:
                    if mine == theirs or mine.startswith(f"{theirs}/") or theirs.startswith(f"{mine}/"):
                        raise GateError(f"{part.name} could write {mine} while {other.name} uses it")
