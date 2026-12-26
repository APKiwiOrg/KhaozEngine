"""Steps that build the managed test projects and run them against the native library of this gate."""

from .projects import INTEROP
from .rosters import class_of, read_results
from .steps import Step, StepFailed, python

SETTINGS = "test-shared/ManagedImageCodec.runsettings"
ORDINARY = "Category!=LiveSocket&Category!=Diagnostic"
REGISTERED = ("(Category=Native|Category=NativePhysics)&VulkanFixture!=Required&GpuCandidate!=Required")


class ManagedBuild(Step):
    """Build test projects in one call, and stage this gate's native library beside them.

    The projects under first are built for a later step, whose tests use them.
    """

    kind = "build"

    def read(self):
        gate = self.gate
        inputs = self.base_inputs(gate.tools.dotnet())
        inputs.value("projects", {project: gate.outputs.inputs(project).key
                                  for project in self.details["projects"] + self.details["first"]})
        return inputs.value("library", gate.build.identities)

    def receipt(self):
        receipt = super().receipt()
        current = all(self.gate.outputs.state(project) == "current" for project in self.details["projects"])
        return receipt if current else None

    def perform(self, log):
        gate = self.gate
        states = {project: gate.outputs.state(project) for project in self.details["projects"]}
        stale = sorted(project for project, state in states.items() if state == "stale")
        for project in stale:
            gate.outputs.forget(project)
        if missing := sorted(stale + self.details["first"]):
            build_projects(self, log, missing, f"-p:KhaozNativeLibPath={gate.build.folder}")
        for project, state in states.items():
            if state == "stale":
                gate.outputs.save(project)
            elif state == "restage":
                gate.outputs.restage(project)
        self._check_world_data(log)
        return {"built": len(stale), "restaged": sum(state == "restage" for state in states.values())}

    def _check_world_data(self, log):
        """MSBuild checks the stage of world data tests only when it runs them itself. Saved outputs hold this library."""
        gate = self.gate
        projects = gate.projects.world_data(self.details["projects"])
        if not projects:
            return
        self.call(log, *python("native/scripts/check-native-abi.py", "--require-domains", "--domains=worlddata", "--binary",
                               gate.rid, gate.build.folder / gate.build.library))
        for project in sorted(projects):
            if gate.build.library not in gate.outputs.native(project):
                raise StepFailed(f"{project} reads world data and has no native library beside it")


OUTSIDE_SCRIPT = "scripts/outside-solution-projects.py"


class Compile(Step):
    """Compile projects that no chosen test project builds. Those outside the solution go through their own script."""

    kind = "build"

    @property
    def _library(self):
        """The environment that names this gate's library, for projects that would otherwise have to find one."""
        closures = map(self.gate.projects.closure, self.details["projects"])
        return {"KhaozNativeLibPath": str(self.gate.build.folder)} if any(INTEROP in closure for closure in closures) else {}

    def read(self):
        gate = self.gate
        inputs = self.base_inputs(gate.tools.dotnet(), gate.tools.python(), environment=self._library)
        inputs.files("script", {OUTSIDE_SCRIPT: gate.tree.files[OUTSIDE_SCRIPT]})
        return inputs.value("projects", {project: gate.outputs.inputs(project).key for project in self.details["projects"]})

    def reads(self, path):
        return not self.gate.reached(path).isdisjoint(self.details["projects"])

    def perform(self, log):
        gate, projects = self.gate, self.details["projects"]
        if all(map(gate.projects.in_solution, projects)):
            build_projects(self, log, projects, *(f"-p:{name}={value}" for name, value in self._library.items()))
            return {}
        refuse_strangers(gate, projects)
        lists = {name: log.with_suffix(f".{name}") for name in ("changed", "affected")}
        lists["changed"].write_text("".join(f"{project}\n" for project in projects), encoding="utf-8")
        lists["affected"].write_text("", encoding="utf-8")
        self.call(log, *python(OUTSIDE_SCRIPT, "build", "--changed", lists["changed"], "--affected", lists["affected"]),
                  environment={**gate.tree.environment, **self._library})
        if f"outside-solution: {len(projects)} projects compiled" not in log.read_text(encoding="utf-8", errors="replace"):
            raise StepFailed(f"{OUTSIDE_SCRIPT} did not compile {', '.join(projects)}")
        return {}


def refuse_strangers(gate, projects):
    if strangers := sorted({path for project in projects for path in gate.projects.strangers(project)}):
        raise StepFailed(f"MSBuild would compile {', '.join(strangers[:3])}, which Git does not hold")


def build_projects(step, log, projects, *options):
    """Build projects of the solution in one call, through a reduced copy of it."""
    gate = step.gate
    refuse_strangers(gate, projects)
    solution = gate.state / f"{step.name.replace(' ', '-')}.slnx"
    gate.projects.write_solution(solution, projects)
    (gate.root / "local-feed").mkdir(exist_ok=True)
    step.call(log, "sh", "scripts/build-release-tests.sh", solution, "-v", "quiet", "-nologo", *options)


class ManagedTests(Step):
    """Run one test project, or one part of it, with vstest."""

    def _environment(self):
        environment = dict(self.details.get("environment", {}))
        if self.details.get("vulkan"):
            vulkan = self.gate.vulkan
            environment = {**vulkan.environment, **environment}
            if fixture := self.details.get("loader"):
                environment["KE_GPU_FIXTURE_SYSTEM_LOADER"] = vulkan.loader
                environment["KHAOZ_NATIVE_VULKAN_LOADER"] = str(self.gate.build.folder / self._product(fixture))
        for name, fixture in self.details.get("libraries", {}).items():
            environment[name] = str(self.gate.build.folder / self._product(fixture))
        return environment

    def _product(self, target):
        product = next((product.path for product in self.gate.build.products if product.target == target), None)
        if product is None:
            raise StepFailed(f"the native build has no {target}")
        return product

    @property
    def filter(self):
        chosen = f"({self.details['filter']})"
        classes = self.details.get("classes")
        if classes:
            return f"{chosen}&({'|'.join(f'FullyQualifiedName~{name}.' for name in classes)})"
        return "&".join([chosen, *(f"FullyQualifiedName!~{name}." for name in self.details.get("without", ()))])

    def read(self):
        gate, project = self.gate, self.details["project"]
        environment = self._environment()
        inputs = self.base_inputs(gate.tools.dotnet(), environment=environment)
        inputs.sets.update(gate.outputs.inputs(project).sets)
        inputs.value("sdk", gate.outputs.inputs(project).values)
        inputs.value("native files", [gate.preset, gate.outputs.native(project)])
        fixtures = [*self.details.get("libraries", {}).values(), *filter(None, [self.details.get("loader")])]
        inputs.value("fixtures", {name: gate.build.identities[self._product(name)] for name in fixtures})
        if suite := self.details.get("suite"):
            inputs.value("roster", gate.rosters.digest(suite))
        inputs.value("known failures", sorted(gate.known_failures.get(suite or self.name, ())))
        if self.details.get("vulkan"):
            inputs.value("graphics", gate.vulkan.files)
        if not gate.projects.closure(project).isdisjoint(gate.projects.asks_git):
            inputs.value("files not added to Git", sorted(gate.tree.files.keys() - gate.tree.tracked))
        return inputs

    def reads(self, path):
        return self.details["project"] in self.gate.reached(path)

    def perform(self, log):
        gate, project = self.gate, self.details["project"]
        if gate.outputs.state(project) != "current":
            raise StepFailed(f"the build output of {project} is not from this tree and native library")
        folder = gate.outputs.folder(project)
        before = gate.outputs.contents(folder)
        environment = self._environment()
        evidence = log.with_suffix("")
        evidence.mkdir(exist_ok=True)
        environment.update({"KE_GOLDEN_EVIDENCE_DIR": str(evidence), "KE_VERIFY_DUMP_DIR": str(evidence)})
        results = evidence / "results.trx"
        # vstest does not read the run settings the project names, which choose the managed image codec.
        settings = [f"/Settings:{SETTINGS}"] if environment.get("KE_NATIVE_TESTS") != "1" else []
        code = self.call(log, "dotnet", "vstest", gate.outputs.library(project), f"/TestCaseFilter:{self.filter}", *settings,
                         f"/ResultsDirectory:{evidence}", f"/Logger:trx;LogFileName={results.name}",
                         "/Logger:console;verbosity=minimal", environment=environment, check=False)
        after = gate.outputs.contents(folder)
        if after != before:
            gate.outputs.forget(project)
            written = sorted(name for name in before.keys() | after.keys() if before.get(name) != after.get(name))
            raise StepFailed(f"a test wrote {', '.join(written[:3])} into {folder.relative_to(gate.root)}, which other parts read")
        if not results.exists():
            raise StepFailed(f"vstest exited with {code} and found no test" if code == 0 else f"vstest exited with {code}")
        return self._verdict(code, *read_results(results))

    def _verdict(self, code, root, results):
        ran = [result for result in results if result.outcome != "NotExecuted"]
        failures = [result for result in ran if result.outcome != "Passed"]
        failed = [result.name for result in failures]
        suite = self.details.get("suite")
        part = "classes" in self.details or "without" in self.details
        unknown = [result.name for result in failures
                   if not self.gate.expects_failure(suite or self.name, result.name, result.message)]
        if unknown:
            more = f" and {len(unknown) - 3} more" if len(unknown) > 3 else ""
            raise StepFailed(f"{len(unknown)} of {len(ran)} tests failed: {', '.join(unknown[:3])}{more}")
        if code != 0 and not failed:
            raise StepFailed(f"vstest exited with {code} although no test failed")
        if not ran and not self.details.get("without"):
            raise StepFailed("no test ran")
        if suite and not part:
            self.gate.rosters.check(suite, root)
        classes = {}
        for result in ran:
            name = class_of(result.name)
            classes[name] = round(classes.get(name, 0) + result.seconds, 3)
        data = {"tests": len(ran), "skipped": len(results) - len(ran), "classes": classes, "known failures": failed}
        if suite and part:
            data["cases"] = [[result.name, result.outcome == "Passed"] for result in results]
        return data


