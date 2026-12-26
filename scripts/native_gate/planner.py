"""Choose the steps a change needs and spread them over parts that never write one folder at the same time."""

from dataclasses import dataclass, field
import posixpath
import re

from . import lint_steps, managed_steps, native_steps
from .suites import Suites, measured
from .tree import GateError, is_compiled, matches

STEPS = {name: getattr(module, name) for module in (native_steps, lint_steps, managed_steps) for name in dir(module)
         if isinstance(getattr(module, name), type)}
GROUPS = ("native-tests", "checks", "lint", "managed", "gpu", "compile", "scripts", "guards")
TREE_GUARDS = ("dashes", "prose", "home-paths", "scratch", "file-size", "agent-instructions", "fp-control-tests")
# Seconds of steps that never ran here, and the share of a part's limit that its steps may fill.
GUESSES = {"Tidy": 13, "SignedEnums": 8, "ManagedTests": 45, "ScriptTest": 25, "RepositoryCheck": 40, "Compile": 60}
FILL = {"lint": 60, "test": 110, "build": 110}
# The most a job runner should give one part of tests.
TEST_LIMIT = 180
# The most projects that one part compiles from nothing.
BATCH = 60
SOURCE_WORKERS = 4
SOURCE_LINE = re.compile(r"\s*(?:(?:[\w./-]+\.(?:c|cpp|h|hpp|m|mm)\s*)*\)?\s*|khaoz_add_doctest\(.*)")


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
        return {"kind": self.kind, "needs": self.needs, "writes": self.writes, "workers": self.workers,
                "steps": [step.describe() for step in self.steps]}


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
    unknown: list = field(default_factory=list)


def make_step(gate, description):
    return STEPS[description["type"]](gate, description["name"], **description["details"])


def native_part(gate):
    return Part("native-build", "build", [native_steps.NativeCompile(gate, "native build")],
                writes=[_relative(gate, gate.unchecked_build.folder)])


class Planner:
    """Plans everything but the native build. It raises NeedsBuild when that has to come first."""

    def __init__(self, gate):
        self.gate = gate
        self.timings = measured(gate, "timings.json")
        self.plan = Plan()

    def make(self):
        chosen = self._choose(wide=False)
        if unknown := self._unknown(chosen):
            chosen = self._choose(wide=True)
            self.plan.unknown = unknown
        pending = {}
        for group, steps in chosen.items():
            if steps and group in self.gate.options.skip:
                self.plan.notes.partial.append(f"{group}: {len(steps)} steps, because of --skip {group}")
                steps = []
            pending[group] = self._pending(steps)
        folder = _relative(self.gate, self.gate.unchecked_build.folder)
        self._add("native-tests", "test", pending["native-tests"], writes=[folder])
        self._add("checks", "lint", pending["checks"])
        self._add_packed("lint", "lint", pending["lint"], workers=SOURCE_WORKERS)
        self._add_managed(pending["managed"], pending["gpu"], pending["compile"])
        self._add_scripts(pending["scripts"])
        self._add_packed("guards", "lint", pending["guards"])
        check_writes(self.plan.parts)
        return self.plan

    def _choose(self, wide):
        """Every step the change reaches, or every step there is."""
        self.plan.notes = Notes()
        suites = Suites(self.gate, self.timings, self.plan.notes, wide)
        chosen = {"native-tests": self._native_tests(wide), "checks": self._checks(wide), "lint": self._lint(),
                  "managed": suites.managed(), "gpu": suites.gpu()}
        tested = {step.details["project"] for step in chosen["managed"] + chosen["gpu"]}
        chosen["compile"] = suites.compile(tested)
        chosen["scripts"] = self._scripts(wide)
        chosen["guards"] = [native_steps.RepositoryCheck(self.gate, name) for name in TREE_GUARDS] if self.gate.options.final else []
        if not chosen["guards"]:
            self.plan.notes.later.append(f"guards over the whole tree: {', '.join(TREE_GUARDS)}")
        self.plan.suites = suites.sharded
        if self.gate.built and (absent := set(self.gate.areas.optional) - set(self.gate.build.domains)):
            self.plan.notes.partial.append(f"native domains {', '.join(sorted(absent))}, because of --domains")
        return chosen

    def _unknown(self, chosen):
        """Changed files that no rule places, or that no step reads apart from the guards over the whole tree."""
        projects, references = self.gate.projects, self.gate.references
        steps = [step for group in chosen.values() for step in group if not isinstance(step, native_steps.RepositoryCheck)]
        return [path for path in sorted(self.gate.changed) if projects.unplaced(path) or not (
            path.endswith(".md") or projects.ignored(path) or references.readers(path, projects)
            or any(step.reads(path) for step in steps))]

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
        parts = [Part(f"{name}-{number}", kind, members, workers=workers, **options)
                 for number, (_, members) in enumerate(bins, 1)]
        self.plan.parts += parts
        return parts

    def _native_tests(self, wide):
        step = native_steps.NativeTests(self.gate, "native tests")
        if not (wide or self._reached(step)):
            return []
        if not self.gate.vulkan:
            self.plan.notes.partial.append("native tests with a GPU driver: this host has no Vulkan loader, driver and layer")
        return [step]

    def _reached(self, step):
        return any(step.reads(path) for path in self.gate.changed)

    def _checks(self, wide):
        gate = self.gate
        steps = [native_steps.NativeCheck(gate, name) for name in (
            "build flags", "floating point scope", "native interface", "library interface", "generated bindings")]
        steps += [native_steps.RepositoryCheck(gate, name) for name in ("doc versions", "whitespace")]
        steps = [step for step in steps if wide or self._reached(step)]
        files = [path for path in gate.tree.files if matches(path, native_steps.FORMATTED)]
        if "native/.clang-format" not in gate.changed:
            files = [path for path in files if path in gate.changed]
        if files:
            steps.insert(0, lint_steps.Format(gate, "format", files=sorted(files)))
        return steps

    def _lint(self):
        """Every changed file through its own source or one that reads it. A final run takes all readers of a changed header."""
        gate, notes = self.gate, self.plan.notes
        changed = [path for path in sorted(gate.changed) if native_steps.native_sources(path)
                   and (is_compiled(path) or path == "native/.clang-tidy" or path.endswith((".cmake", "CMakePresets.json", "CMakeLists.txt")))]
        if not changed:
            return []
        build = gate.build
        chosen, headers = set(), set()
        known = {unit.source for unit in build.units}
        for path in changed:
            if path in known:
                chosen.add(path)
            elif is_compiled(path):
                headers.add(path)
            elif path == "native/.clang-tidy" or self._changes_options(path):
                folder = re.match(r"native/(src/\w+/)", path)
                chosen |= {unit.source for unit in build.units if folder is None or unit.source.startswith(f"native/{folder[1]}")
                           or unit.output.startswith(folder[1])}
        readers = {unit.source: unit for unit in build.readers(headers)}
        if gate.options.final:
            chosen |= readers.keys()
        for header in sorted(headers & gate.tree.files.keys()):
            reading = sorted(source for source, unit in readers.items() if header in build.files_read(unit))
            if not reading:
                notes.hosted.append(f"{header}: no source that this host compiles reads it")
            elif not chosen.intersection(reading):
                chosen.add(min(reading, key=lambda source: len(build.files_read(readers[source]))))
        steps = [kind(gate, f"{label} {source}", source=source) for source in sorted(chosen)
                 for kind, label in ((lint_steps.Tidy, "tidy"), (lint_steps.SignedEnums, "signed enums"))]
        if later := sorted(readers.keys() - chosen):
            notes.later.append(f"lint of {len(later)} more sources that read a changed header")
        return steps

    def _changes_options(self, path):
        """A listing that only gained or lost sources or test cases leaves the options of the other sources alone."""
        now = (self.gate.root / path).read_text(encoding="utf-8") if path in self.gate.tree.files else ""
        changed = set(now.splitlines()) ^ set((self.gate.before(path) or "").splitlines())
        return not all(SOURCE_LINE.fullmatch(line) for line in changed)

    def _scripts(self, wide):
        gate, notes = self.gate, self.plan.notes
        steps = []
        for path in gate.references.tests:
            if not wide and all(path not in gate.references.readers(name, gate.projects) for name in gate.changed):
                continue
            if reason := gate.references.elsewhere.get(path):
                notes.hosted.append(f"{path}: {reason}")
                continue
            step = native_steps.ScriptTest(gate, path)
            seconds = self.timings.get(path, 0)
            if seconds > TEST_LIMIT and not gate.options.final and not step.receipt():
                notes.later.append(f"{path}, which took {seconds:.0f} s")
            else:
                steps.append(step)
        return steps

    def _add_managed(self, managed, gpu, compiles):
        """Build first, then test. Compiling the other projects may write what a test runs from, so it comes last."""
        gate = self.gate
        projects = sorted({step.details["project"] for step in managed + gpu})
        needs = []
        for number, members in enumerate(self._batches(projects), 1):
            tests = [project for project in members if project in projects]
            step = managed_steps.ManagedBuild(gate, f"managed build {number}", projects=tests, first=sorted(set(members) - set(tests)))
            self._add(f"managed-build-{number}", "build", [step], needs=needs, writes=_build_folders(gate, members))
            needs = [f"managed-build-{number}"]
        parts = self._add_packed("managed", "test", managed, needs=needs) + self._add_packed("gpu", "test", gpu, needs=needs)
        for part in parts:
            part.reads = [f"{posixpath.dirname(step.details['project'])}/bin" for step in part.steps]
        self._chain(self._add_packed("compile", "build", compiles),
                    lambda step: _build_folders(gate, step.details["projects"]))

    def _batches(self, projects):
        """What to build for these test projects, dependencies first, in lists that each fit a part."""
        outputs, closure = self.gate.outputs, self.gate.projects.closure
        states = {project: outputs.state(project) for project in projects}
        stale = set().union(*(closure(project) for project, state in states.items() if state == "stale"))
        order = sorted(stale, key=lambda project: (len(closure(project)), project))
        batches = [order[start:start + BATCH] for start in range(0, len(order), BATCH)]
        if staged := [project for project, state in states.items() if state == "restage" and project not in stale]:
            batches = [*batches[:-1], [*(batches[-1] if batches else []), *staged]]
        return batches

    def _add_scripts(self, steps):
        """A script test that names dotnet may build a project in place, so it has the build folders to itself."""
        apart = [step for step in steps if "dotnet" in self.gate.references.texts.get(step.name, "")]
        self._add_packed("scripts", "test", [step for step in steps if step not in apart])
        everything = _build_folders(self.gate, self.gate.projects.graph)
        self._chain(self._add_packed("dotnet-scripts", "test", apart), lambda step: everything)

    def _chain(self, parts, writes):
        """Let parts that write build folders wait for each other and for all that read or write such folders."""
        before = [part.name for part in self.plan.parts if part.name.startswith(("managed", "gpu", "compile"))
                  and part not in parts]
        for part in parts:
            part.writes = sorted({folder for step in part.steps for folder in writes(step)})
            part.needs = list(before)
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


def _build_folders(gate, projects):
    members = {member for project in projects for member in gate.projects.closure(project)}
    return sorted({f"{posixpath.dirname(project)}/{folder}" for project in members for folder in ("bin", "obj")})


def _relative(gate, folder):
    return folder.relative_to(gate.root).as_posix()
