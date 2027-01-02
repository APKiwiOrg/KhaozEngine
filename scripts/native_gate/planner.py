"""Choose the steps of a run and spread them over parts that never write one folder at the same time."""

from dataclasses import dataclass, field
import posixpath
import re

from check_conventions import CHECKS

from . import lint_steps, lint_tests, managed_steps, native_steps
from .gate import NATIVE
from .include_check import job_name
from .projects import INTEROP
from .rosters import MOLTENVK
from .script_tests import selected_tests
from .suites import RENDER, VULKAN, Suites
from .timings import measured
from .tree import GateError, is_compiled, matches

STEPS = {name: getattr(module, name) for module in (native_steps, lint_steps, lint_tests, managed_steps) for name in dir(module)
         if isinstance(getattr(module, name), type)}
GROUPS = ("native-tests", "checks", "lint", "managed", "gpu", "guards")
# Per file allowances of the repository's guards. A changed one names a file that the branch changed as well.
BASELINES = (".filesize-baseline", ".testhealth-baseline")
# Almost no managed test plays a sound, and all of them take over an hour.
AUDIO = ("KhaozEngine.Audio.Tests/", "KhaozEngine.Native.Tests/", "KhaozEngine.Showcase.Tests/")
# A change in these folders rarely shows in the GPU suites, which take half an hour.
WITHOUT_GPU = ("native/src/audio/", "native/src/physics/", "native/src/worlddata/")
# Hosted CI runs a part of the GPU suites by itself. After a change here the whole of them has to be started by hand.
HOSTED_GPU = re.compile(r"native/src/(gpu|render)/|native/include/khaoz/khaoz_(assets|gpu|render)|native/managed/[\w.]*(Assets|Gpu|Render)"
                        r"|KhaozEngine\.[^/]*(Gpu|Render)|tools/KhaozEngine\.ShaderBuild/|build/(KhaozEngine\.Shaders|slangc)")
VULKAN_BACKEND = re.compile(r"native/src/gpu/.*vulkan|KhaozEngine\.Gpu\.Vulkan/")
# Only a dev preset reads these headers, and no job builds with one.
PRECOMPILED = "native/cmake/precompiled/"
# The jobs of Product CI that hold what the gate leaves out.
PRODUCT, PRODUCT_TESTS, TOOLING = "Linux x64 product", "Test: product", "Test: tooling"
LINT, TIDY = "Test: native-lint", "Test: native-tidy"
WORKFLOWS = ".github/workflows/"
# Window tests of a Mac. They take the focus or open windows on the desktop, so no run of the gate has them.
COCOA_TESTS = ("platform.CocoaDeferredWarp", "CocoaInputPreferences", "CocoaGestureDelivery")
METAL_WINDOW_CLASSES = ("MetalCandidateWindowFrameGpuTests", "MetalWindowCaptureGpuTests")
# What the Metal window classes cover: the windows, their presentation and the close of a device.
METAL_WINDOWS = re.compile(r"KhaozEngine\.(Windowing|Platform|Gpu\.Metal)/|KhaozEngine\.Game(\.\w+)?/GameApp"
                           r"|KhaozEngine\.Gpu/.*(Close|Window|Swapchain|Frame(Capture|Submission)|Device(Context|Liveness))"
                           r"|KhaozEngine\.Render\.Tests/Gpu/(Metal\w*Window|QualificationStartup)|native/managed/KhaozNative\.Platform"
                           r"|native/src/(platform/(?!tests/)|gpu/metal/)|native/src/gpu/(presentation/(?!.*vulkan)|device_|frame_)"
                           r"|native/tests/(gpu|metal)_window_fixture")
# Seconds of steps that never ran here, and the share of a part's limit that its steps may fill.
GUESSES = {"Tidy": 13, "LintTest": 40, "ManagedTests": 45, "ManagedBuild": 90, "NativeTests": 90, "RepositoryCheck": 15}
FILL = {"lint": 60, "test": 110}
LINT_WORKERS = 4
# The most projects that one part compiles from nothing.
BATCH = 60
# Seconds of managed tests in a working run. Nearly every native change reaches over three hours of them.
MANAGED_BUDGET = 900


@dataclass
class Part:
    name: str
    kind: str
    steps: list
    needs: list = field(default_factory=list)
    writes: list = field(default_factory=list)
    reads: list = field(default_factory=list)
    workers: int = 1
    # What its steps took before, or a guess.
    seconds: float = 0
    # It holds one of the few places for long work and runs to its end there.
    heavy: bool = False

    def describe(self):
        return {"steps": [step.describe() for step in self.steps], "workers": self.workers, "heavy": self.heavy}


@dataclass
class Notes:
    """What a run does not cover."""

    partial: list = field(default_factory=list)  # The change needs it and this run leaves it out.
    later: list = field(default_factory=list)  # A working run leaves it to --final.
    script_classes: list = field(default_factory=list)
    hosted: list = field(default_factory=list)  # A pull request cannot merge before Product CI passed it.
    by_hand: list = field(default_factory=list)  # Commands for what neither the gate nor Product CI does.
    only_here: list = field(default_factory=list)  # This run builds these and no job of Product CI does.
    by_nobody: list = field(default_factory=list)  # Neither this run nor Product CI builds these.
    # The precompiled headers of this final run can hide a missing include in what the change reaches.
    include_check: bool = False


@dataclass
class Plan:
    parts: list = field(default_factory=list)
    unchanged: list = field(default_factory=list)
    suites: dict = field(default_factory=dict)
    notes: Notes = field(default_factory=Notes)


def make_step(gate, description):
    return STEPS[description["type"]](gate, description["name"], **description["details"])


def native_part(gate, target=None):
    details = {"target": target} if target else {}
    return Part("native-build", "build", [native_steps.NativeCompile(gate, "native build", **details)])


class Planner:
    """Plans everything but the native build.

    A final run takes what Product CI cannot show or shows too late: the native tests, checks and GPU suites of this
    host, the lint of what only a Mac compiles, and the guards. It leaves out whole areas, by their folders alone. A
    working run follows the project graph and the names of files, and can miss a test.
    """

    def __init__(self, gate):
        self.gate = gate
        self.final = gate.options.final
        self.timings = measured("timings.json")
        self.plan = Plan()
        self.changed = {path for path in gate.changed if not gate.is_prose(path)}
        self.native = any(path.startswith(NATIVE) for path in self.changed)
        self.metal_windows = any(map(METAL_WINDOWS.match, self.changed))
        graph = set(gate.projects.graph) if self.changed else set()
        self.reached = graph if self.final else set().union(*map(self._reached, self.changed))
        self.needs_build = self.native or bool(self.reached and self.reached.intersection([*gate.projects.tests, VULKAN]))
        # The scope rules of Product CI select the job for every such change, so an answer can always come.
        self.needs_include_check = self.final and gate.hides_includes and any(path.startswith("native/") for path in self.changed)

    def _reached(self, path):
        """The projects a change can affect."""
        gate, projects = self.gate, self.gate.projects
        if owner := projects.owner(path):
            return projects.users(owner)
        if path.startswith("native/"):
            names = AUDIO if path.startswith("native/src/audio/") else ""
            return {project for project in (*projects.tests, *projects.outside, VULKAN)
                    if gate.reaches_managed(path) and project.startswith(names) and INTEROP in projects.closure(project)}
        return set() if path in BASELINES or gate.is_tooling(path) else set(projects.graph)

    def make(self):
        suites, notes = Suites(self.gate), self.plan.notes
        script_tests = list(selected_tests(self.gate))
        script_steps = [step for project, classes, inputs in script_tests for step in suites.script_tests(project, classes, inputs)]
        groups = {
            "native-tests": self._native_tests(), "checks": self._checks(), "lint": self._lint(),
            "managed": self._managed(suites) + script_steps, "gpu": self._gpu(suites), "guards": self._guards()}
        built = {project for step in groups["managed"] + groups["gpu"] for project in step.details["projects"]}
        if others := self.reached.difference(*map(self.gate.projects.closure, built)):
            notes.hosted.append(f"the compile of {len(others)} projects that no step here builds: {PRODUCT}")
        if "managed" not in self.gate.options.skip:
            notes.script_classes.extend(f"{project}: {', '.join(classes)}" for project, classes, _ in script_tests)
        if self.changed or notes.script_classes:
            scope = "remaining " if notes.script_classes else ""
            notes.hosted.append(f"the {scope}tests of the repository's scripts: {TOOLING}, Tooling validation and {LINT}")
        for group in self.gate.options.skip:
            if groups[group]:
                notes.partial.append(f"{group}: {len(groups[group])} steps, because of --skip {group}")
                groups[group] = []
        if self.final:
            branch = self.gate.tree.git("branch", "--show-current").decode().strip() or "BRANCH"
            notes.by_hand += hosted_gpu_runs(self.changed, branch)
        if self.needs_include_check:
            notes.include_check = True
            notes.hosted.append(f"the include check, since precompiled headers hide a missing include: {job_name(self.gate.rid)}")
        groups = {group: self._pending(steps) for group, steps in groups.items()}
        # A finding here means a changed file, and what runs after it would have to run again.
        findings = (self._add_packed("checks", "lint", [step for step in groups["checks"] if step.kind == "lint"])
                    + self._add_packed("script-tests", "test", [step for step in groups["checks"] if step.kind == "test"])
                    + self._add_packed("guards", "lint", groups["guards"], workers=LINT_WORKERS)
                    + self._add_packed("lint", "lint", groups["lint"], workers=LINT_WORKERS))
        needs = [] if self.gate.options.go_on else [part.name for part in findings]
        self._add_packed("native-tests", "test", groups["native-tests"], needs=needs)
        self._add_managed(groups["managed"], groups["gpu"], needs)
        self.plan.suites = suites.divided
        check_writes(self.plan.parts)
        return self.plan

    def _managed(self, suites):
        self._name_outside()
        reached = [project for project in self.gate.projects.tests if project in self.reached]
        if not self.final:
            return self._affordable(reached, suites)
        if reached:
            self.plan.notes.hosted.append(f"the tests of {len(reached)} managed projects, their GPU suites aside: {PRODUCT_TESTS}")
        return []

    def _name_outside(self):
        """Name the reached test projects outside the solution. No other run says that nobody ran them here."""
        gate = self.gate
        reached = set().union(*map(self._reached, self.changed)).difference([VULKAN])
        workflows = gate.tree.texts(path for path in gate.tree.files if path.startswith(WORKFLOWS))
        named = []
        for project in filter(reached.__contains__, gate.projects.outside):
            files = sorted(posixpath.basename(path) for path, text in workflows.items() if project in text)
            named.append(f"{posixpath.basename(project).removesuffix('.csproj')} ({', '.join(files) or 'no workflow'})")
        if named:
            self.plan.notes.hosted.append(f"the tests of {len(named)} projects outside the solution, which only their own workflows "
                                          f"start, by changed paths or by hand: {', '.join(named)}")

    def _affordable(self, projects, suites):
        """The tests of the projects that changed themselves and then the shortest, as many as the budget holds."""
        changed = set(map(self.gate.projects.owner, self.changed))
        steps = {project: suites.tests(project) for project in projects}
        seconds = {project: sum(map(self._seconds, members)) for project, members in steps.items()}
        chosen, left, spent = [], [], 0
        for project in sorted(projects, key=lambda project: (project not in changed, seconds[project], project)):
            if spent + seconds[project] > MANAGED_BUDGET:
                left.append(posixpath.basename(project).removesuffix(".csproj"))
                continue
            spent += seconds[project]
            chosen += steps[project]
        if left:
            self.plan.notes.hosted.append(f"the tests of {len(left)} managed projects, beyond the {MANAGED_BUDGET // 60} minutes "
                                          f"of a working run, {', '.join(sorted(left))}: {PRODUCT_TESTS}")
        return chosen

    def _native_tests(self):
        if self.native and not self.gate.vulkan:
            self.plan.notes.partial.append("native tests with a GPU driver: this host has no Vulkan loader, driver and layer")
        if self.native and self.gate.is_mac:
            self.plan.notes.hosted.append(f"the window tests {', '.join(COCOA_TESTS)}: Build: native")
        parts = {"native tests": "others", "native tests of worlddata": "worlddata",
                 **({"native tests on Vulkan": "vulkan"} if self.gate.vulkan else {})}
        return [native_steps.NativeTests(self.gate, name, part=part) for name, part in parts.items()] if self.native else []

    def _checks(self):
        gate = self.gate
        steps = [native_steps.RepositoryCheck(gate, "whitespace"), *self._lint_tests()]
        if self.native:
            files = [path for path in gate.tree.files if matches(path, native_steps.FORMATTED) and (self.final or path in self.changed)]
            steps += [native_steps.NativeCheck(gate, name) for name in native_steps.NativeCheck.NAMES]
            steps += [lint_steps.Format(gate, "format", files=sorted(files))] if files else []
        return steps

    def _lint_tests(self):
        """The Python tests of the native scripts that a change reaches. A wrong count there costs a whole Product CI run."""
        reached = lint_tests.reached(self.gate.tree, self.changed) if self.changed else {}
        if slow := sorted(reached.keys() & lint_tests.LONG):
            self.plan.notes.hosted.append(f"the tests {', '.join(slow)}, which take minutes: {LINT}")
        return [lint_tests.LintTest(self.gate, name, test=name, reads=reads) for name, reads in reached.items() if name not in slow]

    def _guards(self):
        """The conventions that Product CI checks. The names of the required tests keep a receipt of their own inputs."""
        own = {"required test names": native_steps.RequiredTestNames}
        return [own.get(name, native_steps.RepositoryCheck)(self.gate, name) for name in CHECKS]

    def _lint(self):
        """Each changed source, one that reads each changed header, and in a final run all that only a Mac compiles."""
        gate, notes = self.gate, self.plan.notes
        if not self.native:
            return []
        units, chosen, wanted, of_mac = gate.build.units, set(), self.changed & gate.tree.files.keys(), set()
        if not self.final:
            notes.later.append("lint of every source that only a Mac compiles")
        elif gate.is_mac:
            of_mac = lint_steps.mac_sources(gate)
            wanted |= of_mac
        else:
            notes.partial.append("lint of what only a Mac compiles: this host is no Mac")
        for path in sorted(wanted):
            if path in units:
                chosen.add(path)
            elif path.startswith(PRECOMPILED):
                # The lint database leaves these headers out, so no source of it stands in for one.
                if path in self.changed:
                    (notes.only_here if gate.hides_includes else notes.by_nobody).append(path)
            elif path.startswith("native/") and is_compiled(path) and not path.startswith("native/third_party/"):
                if readers := gate.build.readers(path):
                    # Hosted lint reads the other headers through every reader, but not the lines for a Mac.
                    chosen.update(gate.build.readers_by_definitions(path) if path in of_mac & self.changed else readers[:1])
                elif path in self.changed:
                    notes.hosted.append(f"{path}, which no source reads that this host compiles: Build: native")
        notes.hosted.append(f"lint of {len(units.keys() - chosen)} other sources: {TIDY}")
        return [lint_steps.Tidy(gate, f"tidy {source}", source=source) for source in sorted(chosen)]

    def _gpu(self, suites):
        steps, notes = [], self.plan.notes
        if not {RENDER, VULKAN} & self.reached:
            return []
        if not self.final and all(path.startswith(WITHOUT_GPU) for path in self.changed if self._reached(path)):
            notes.later.append(f"GPU suites after a change in {', '.join(WITHOUT_GPU)} alone")
            return []
        if RENDER in self.reached:
            if self.gate.is_mac:
                steps += suites.metal()
                if not (self.final and self.metal_windows):
                    notes.hosted.append(f"the window tests of {', '.join(METAL_WINDOW_CLASSES)}: the Metal leg of the merge queue, "
                                        "a pull request has none")
            else:
                notes.partial.append("Metal suites: this host is no Mac")
        if self.gate.vulkan:
            vulkan = suites.vulkan()
            steps += [step for step in vulkan if self.reached.issuperset(step.details["projects"])]
            for group in self.gate.rosters.groups:
                suite = next((step for step in vulkan if step.name.rstrip(" 0123456789") == group["suite"]), None)
                if suite is None:
                    raise GateError(f"{MOLTENVK} names {group['suite']}, which is no suite")
                if suite in steps and "absent" in group:
                    rows = self.gate.rosters.rows(suite.details["expected"]["roster"], group["absent"])
                    notes.hosted.append(f"{len(rows)} rows of {len(group['absent'])} tests in {group['suite']}: {group['reason']}")
        else:
            notes.partial.append("Vulkan suites: this host has no Vulkan loader, driver and validation layer")
        return steps

    def _pending(self, steps):
        pending = []
        for step in steps:
            if receipt := step.receipt():
                self.plan.unchanged.append((step, receipt))
            else:
                pending.append(step)
        return pending

    def _seconds(self, step):
        if step.estimated_seconds is not None:
            return step.estimated_seconds
        return self.timings.get(step.name, GUESSES.get(type(step).__name__, 10))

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
        parts = [Part(f"{name}-{number}", kind, members, workers=workers, seconds=seconds, **options)
                 for number, (seconds, members) in enumerate(bins, 1)]
        self.plan.parts += parts
        return parts

    def _add_managed(self, managed, gpu, needs):
        """Build what the tests need, dependencies first, and then test."""
        projects = self.gate.projects
        tests = {project for step in managed + gpu for project in step.details["projects"]}
        members = sorted(set().union(*map(projects.closure, tests)), key=lambda project: (len(projects.closure(project)), project))
        builds = []
        for number, start in enumerate(range(0, len(members), BATCH), 1):
            batch = members[start:start + BATCH]
            builds.append(managed_steps.ManagedBuild(self.gate, f"managed build {number}", projects=batch, tests=sorted(tests.intersection(batch))))
        for step in self._pending(builds):
            name, writes = step.name.replace(" ", "-"), self._build_folders(step.details["projects"])
            self.plan.parts.append(Part(name, "build", [step], needs=needs, writes=writes, seconds=self._seconds(step)))
            needs = [*needs, name]
        for part in self._add_packed("managed", "test", managed, needs=needs) + self._add_packed("gpu", "test", gpu, needs=needs):
            part.reads = [f"{posixpath.dirname(project)}/bin" for step in part.steps for project in step.details["projects"]]

    def _build_folders(self, projects):
        members = set().union(*map(self.gate.projects.closure, projects))
        return sorted(f"{posixpath.dirname(project)}/{folder}" for project in members for folder in ("bin", "obj"))


def hosted_gpu_runs(changed, branch):
    """A pull request and the merge queue run the golden subset on Vulkan, and a pull request opens no window on Metal."""
    whole, windows, vulkan = (any(map(rule.match, changed)) for rule in (HOSTED_GPU, METAL_WINDOWS, VULKAN_BACKEND))
    legs = []
    if whole or windows:
        legs.append(f"-f legs=metal-native -f renderer={'native' if not windows else 'both' if whole else 'ordinary'}")
    if whole:
        legs.append("-f legs=vulkan-native -f renderer=both")
    if vulkan:
        legs.append("-f legs=windows-vulkan-native")
    return [f"gh workflow run cross-platform-gpu.yml --ref {branch} {leg}" for leg in legs]


def check_writes(parts):
    """Refuse a plan in which a part could write a folder while another one reads or writes it. A part names all it waits for."""
    for part in parts:
        for other in parts:
            if part is other or part.name in other.needs or other.name in part.needs:
                continue
            for mine in part.writes:
                for theirs in other.writes + other.reads:
                    if mine == theirs or mine.startswith(f"{theirs}/") or theirs.startswith(f"{mine}/"):
                        raise GateError(f"{part.name} could write {mine} while {other.name} uses it")
