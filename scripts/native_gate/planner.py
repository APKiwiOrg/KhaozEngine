"""Choose the steps a change needs and spread them over parts that never write one folder at the same time."""

from dataclasses import dataclass, field
import posixpath
import re

from . import fault_steps, lint_steps, managed_steps, native_steps
from .suites import Suites, affected_projects, measured
from .tree import GateError, is_compiled, matches

STEPS = {name: getattr(module, name) for module in (native_steps, lint_steps, managed_steps, fault_steps) for name in dir(module)
         if isinstance(getattr(module, name), type)}
GROUPS = ("native-tests", "checks", "lint", "managed", "gpu", "scripts", "guards")
TREE_GUARDS = ("dashes", "prose", "home-paths", "scratch", "file-size", "agent-instructions", "fp-control-tests")
# Seconds of steps that never ran here, and the share of a part's limit that its steps may fill.
GUESSES = {"Tidy": 13, "SignedEnums": 8, "Parse": 10, "ManagedTests": 45, "ScriptTest": 25, "RepositoryCheck": 40}
FILL = {"lint": 60, "test": 110}
# The most a job runner should give one part of tests.
TEST_LIMIT = 180
SOURCE_WORKERS = 4
SOURCE_LINE = re.compile(r"\s*(?:(?:[\w./-]+\.(?:c|cpp|h|hpp|m|mm)\s*)*\)?\s*|khaoz_add_doctest\(.*)")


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


class Planner:
    """Plans everything after the native build, whose dependency log it reads."""

    def __init__(self, gate, timings=None):
        self.gate = gate
        self.timings = timings if timings is not None else measured(gate, "timings.json")
        self.plan = Plan()
        self.suites = Suites(gate, self.timings, self.plan.leave_out)
        # Lint alone never widens, since it reads nothing but the sources its dependency log names.
        self.unplaced = sorted(path for path in gate.changed if gate.projects.unplaced(path))

    def make(self):
        steps = {}
        for group, choose in (("native-tests", self._native_tests), ("checks", self._checks), ("lint", self._lint),
                              ("managed", self.suites.managed), ("gpu", self.suites.gpu), ("scripts", self._scripts),
                              ("guards", self._guards)):
            chosen = choose()
            if chosen and group in self.gate.options.skip:
                self.plan.leave_out(f"{group}: {len(chosen)} steps, because of --skip {group}", by_request=True)
                chosen = []
            steps[group] = self._pending(chosen)
        faults = self._pending(self._faults())
        folder = _relative(self.gate, self.gate.build.folder)
        self._add("native-tests", "test", steps["native-tests"], writes=[folder])
        self._add("checks", "lint", steps["checks"])
        self._add_packed("lint", "lint", steps["lint"], workers=SOURCE_WORKERS)
        self._add_managed(steps["managed"], steps["gpu"], faults)
        self._add_scripts(steps["scripts"])
        self._add_packed("guards", "lint", steps["guards"])
        check_writes(self.plan.parts)
        self.plan.suites = self.suites.sharded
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
            if not reading and header in gate.tree.files:
                self.plan.leave_out(f"{header}: no source this host compiles reads it")
            elif reading and not chosen.intersection(reading):
                chosen.add(min(reading, key=lambda source: len(build.files_read(readers[source]))))
        steps = [kind(gate, f"{label} {source}", source=source) for source in sorted(chosen)
                 for kind, label in ((lint_steps.Tidy, "tidy"), (lint_steps.SignedEnums, "signed enums"))]
        if later := sorted(readers.keys() - chosen):
            self.plan.leave_out(f"lint of {len(later)} more sources that read a changed header: --final takes them")
            if gate.fast_build:
                steps += [lint_steps.Parse(gate, f"parse {source}", source=source) for source in later]
        return steps

    def _changes_options(self, path):
        """A listing that only gained or lost sources or test cases leaves the options of the other sources alone."""
        now = (self.gate.root / path).read_text(encoding="utf-8") if path in self.gate.tree.files else ""
        changed = set(now.splitlines()) ^ set((self.gate.before(path) or "").splitlines())
        return not all(SOURCE_LINE.fullmatch(line) for line in changed)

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
        for path in gate.references.tests if self.unplaced else sorted(
                gate.references.affected(gate.changed, gate.projects.ignored)):
            step = native_steps.ScriptTest(gate, path)
            seconds = self.timings.get(path, 0)
            if reason := gate.references.elsewhere.get(path):
                self.plan.leave_out(f"{path}: {reason}")
            elif seconds > TEST_LIMIT and not gate.options.final and not step.receipt():
                self.plan.leave_out(f"{path}: it took {seconds:.0f} s, so --final runs it")
            else:
                steps.append(step)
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


def _relative(gate, folder):
    return folder.relative_to(gate.root).as_posix()
