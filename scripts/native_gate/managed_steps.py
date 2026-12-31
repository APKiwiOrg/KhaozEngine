"""Steps that build the managed projects and run their tests against the native library of this gate."""

import os
from pathlib import Path
import posixpath

from .receipts import read_json, stamp, write_json
from .rosters import class_of, read_results
from .sources import renew
from .steps import Step, StepFailed
from .tree import GateError

SETTINGS = "test-shared/ManagedImageCodec.runsettings"
ORDINARY = "Category!=LiveSocket&Category!=Diagnostic"
REGISTERED = ("(Category=Native|Category=NativePhysics)&VulkanFixture!=Required&GpuCandidate!=Required")
CONFIGURATION = "Release"


class ManagedStep(Step):
    def files(self):
        return self.gate.managed_files(self.details["projects"])

    def tools(self):
        return [self.gate.tools.dotnet(), self.gate.tools.python(), *self.gate.tools.compiler()]

    def outside(self):
        feed = self.gate.root / "local-feed"
        return [self.gate.preset, {path.name: stamp(path) for path in feed.glob("*.nupkg")}]

    def folder(self, project):
        """The one output folder that holds a project's program."""
        base = self.gate.root / posixpath.dirname(project) / "bin" / CONFIGURATION
        found = [path.parent for path in base.glob(f"*/{Path(project).stem}.dll")]
        if len(found) != 1:
            raise GateError(f"{project} has {len(found)} Release outputs, expected one")
        return found[0]

    def record(self, project):
        return self.gate.state / "managed" / f"{Path(project).stem}.json"


def contents(folder):
    """The files of a build. Some tests keep scratch files beside them, in folders with a leading dot."""
    found = {}
    for base, folders, names in os.walk(folder):
        folders[:] = [name for name in folders if not name.startswith(".")]
        found.update((os.path.relpath(os.path.join(base, name), folder), stamp(os.path.join(base, name))) for name in names)
    return found


class ManagedBuild(ManagedStep):
    """Build projects in one call, through a reduced copy of the solution. Tests of this run use some of them."""

    kind = "build"

    def environment(self):
        # Some test projects copy their native fixtures only for a build that says it is for native tests.
        return {"KE_NATIVE_TESTS": "1"}

    def receipt(self):
        return None if self.details["tests"] else super().receipt()

    def _compiled(self):
        """The assemblies that any build of the worktree compiled."""
        folders = (self.gate.root / posixpath.dirname(project) / "obj" / CONFIGURATION for project in self.gate.projects.graph)
        return [path for folder in folders for path in folder.glob("*/*.dll")]

    def perform(self, log):
        gate, projects = self.gate, self.details["projects"]
        owner = gate.projects.owner
        renew(gate, "managed", [path for path in gate.tree.files if owner(path) or not path.startswith(("native/", "scripts/"))],
              gate.tools.dotnet(), self._compiled(), lambda path: [owner(path)] if owner(path) else gate.projects.graph)
        solution = gate.state / f"{self.name.replace(' ', '-')}.slnx"
        gate.projects.write_solution(solution, projects)
        (gate.root / "local-feed").mkdir(exist_ok=True)
        library = [f"-p:KhaozNativeLibPath={gate.build.folder}"] if gate.built is not None else []
        self.call(log, "sh", "scripts/build-release-tests.sh", solution, "-v", "quiet", "-nologo", *library,
                  environment=self.environment())
        for project in self.details["tests"]:
            write_json(self.record(project), {"run": gate.run.name, "files": contents(self.folder(project))})
        return {}


def class_filter(classes):
    return f"({'|'.join(f'FullyQualifiedName~{name}.' for name in classes)})"


class ManagedTests(ManagedStep):
    """Run one test project, or one part of it, with vstest."""

    allow_all_skipped = False

    def environment(self):
        environment = dict(self.details["environment"])
        if self.details.get("vulkan"):
            vulkan = self.gate.vulkan
            environment = {**vulkan.environment, "KE_GPU_FIXTURE_SYSTEM_LOADER": vulkan.loader, **environment}
            if fixture := self.details.get("loader"):
                environment["KHAOZ_NATIVE_VULKAN_LOADER"] = self.gate.build.product(fixture)
        libraries = self.details.get("libraries", {})
        return environment | {name: self.gate.build.product(fixture) for name, fixture in libraries.items()}

    def outside(self):
        return [super().outside(), self.gate.vulkan.files if self.details.get("vulkan") else None]

    @property
    def filter(self):
        chosen = self.details["filter"]
        if classes := self.details.get("classes"):
            return f"{chosen}&{class_filter(classes)}"
        return "&".join([chosen, *(f"FullyQualifiedName!~{name}." for name in self.details.get("without", ()))])

    def perform(self, log):
        project, = self.details["projects"]
        folder = self.folder(project)
        built = read_json(self.record(project))
        if built != {"run": self.gate.run.name, "files": contents(folder)}:
            raise StepFailed(f"the output of {project} is not what this run built")
        environment = self.environment()
        evidence = log.with_suffix("")
        evidence.mkdir(exist_ok=True)
        environment.update({"KE_GOLDEN_EVIDENCE_DIR": str(evidence), "KE_VERIFY_DUMP_DIR": str(evidence)})
        results = evidence / "results.trx"
        # vstest does not read the run settings the project names, which choose the managed image codec.
        settings = [f"/Settings:{SETTINGS}"] if environment.get("KE_NATIVE_TESTS") != "1" else []
        code = self.call(log, "dotnet", "vstest", folder / f"{Path(project).stem}.dll", f"/TestCaseFilter:{self.filter}", *settings,
                         f"/ResultsDirectory:{evidence}", f"/Logger:trx;LogFileName={results.name}",
                         "/Logger:console;verbosity=minimal", environment=environment, check=False,
                         draws=environment.get("KE_GPU_TESTS") == "1")
        after = contents(folder)
        if written := sorted(name for name in built["files"].keys() | after.keys() if built["files"].get(name) != after.get(name)):
            raise StepFailed(f"a test wrote {', '.join(written[:3])} into {folder.relative_to(self.gate.root)}, which other parts read")
        if not results.exists():
            raise StepFailed(f"vstest exited with {code} and left no results")
        return self._verdict(code, *read_results(results))

    def result_class(self, result):
        return class_of(result.name)

    def _verdict(self, code, root, results):
        ran = [result for result in results if result.outcome != "NotExecuted"]
        failed = [result for result in ran if result.outcome != "Passed"]
        expected = self.details["expected"]
        known = expected.get("failures", {})
        if code != 0 and not failed:
            raise StepFailed(f"vstest exited with {code} although no test failed")
        classes = {}
        for result in ran:
            name = self.result_class(result)
            classes[name] = round(classes.get(name, 0) + result.seconds, 3)
        timings = {"classes": classes}
        if group := self.details.get("timing_group"):
            timings["timing group"] = group
        unknown = [result for result in failed if result.name not in known or known[result.name] not in result.message]
        if unknown:
            more = f" and {len(unknown) - 3} more" if len(unknown) > 3 else ""
            raise StepFailed(f"{len(unknown)} of {len(ran)} tests failed: {', '.join(result.name for result in unknown[:3])}{more}",
                             data=timings, tests=unknown)
        # A part may have no test by now. The run counts the tests of all parts together.
        divided = any(label in self.details for label in ("classes", "without", "part"))
        if not ran and not divided and not self.allow_all_skipped:
            raise StepFailed("no test ran")
        data = {**timings, "tests": len(ran), "skipped": len(results) - len(ran), "known failures": len(failed)}
        if expected and divided:
            data["cases"] = [[result.name, result.outcome] for result in results]
        elif expected:
            try:
                data["fixed"] = self.gate.rosters.check(expected, root)
            except StepFailed as error:
                raise StepFailed(str(error), data=timings) from error
        return data


class ScriptTests(ManagedTests):
    """Run selected tooling classes and verify their owners from the TRX test definitions."""

    allow_all_skipped = True

    def files(self):
        inputs = self.details["inputs"]
        files = self.gate.managed_files([*self.details["projects"], *inputs["projects"]])
        return [files, {path: self.gate.tree.files.get(path) for path in inputs["files"]}]

    def final_files(self):
        return [super().final_files(), self.files()]

    @staticmethod
    def normalized_owner(name):
        return name.replace("+", ".")

    def result_class(self, result):
        return self.normalized_owner(result.owner or "")

    @property
    def filter(self):
        classes = self.details["selected_classes"]
        return class_filter(sorted(set(classes) | {self.normalized_owner(name) for name in classes}))

    def _verdict(self, code, root, results):
        selected = {self.normalized_owner(name) for name in self.details["selected_classes"]}
        found = {self.result_class(result) for result in results}
        ran = {self.result_class(result) for result in results if result.outcome != "NotExecuted"}
        skipped = {"skipped classes": sorted((selected & found) - ran)}
        if missing := sorted(selected - found):
            raise StepFailed(f"no result for selected classes: {', '.join(missing)}", data=skipped)
        try:
            return super()._verdict(code, root, results) | skipped
        except StepFailed as error:
            error.data = (error.data or {}) | skipped
            raise
