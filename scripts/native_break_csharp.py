"""Compile C# projects with a deliberate fault and run built tests on them, in a copy of the test output."""

from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
import json
import os
from pathlib import Path
import queue
import re
import shutil
import subprocess
import threading
import time
import xml.etree.ElementTree as xml

from native_break_faults import CONTROL, ROOT, ControlFailure
from native_break_runs import CONTROL_LIMIT, clone, ending_of, first_error, last_lines, limit_for, run_limited

CONFIGURATION = "Release"
MANAGED_CODEC = ROOT / "test-shared/ManagedImageCodec.runsettings"
TRX = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
FILTER_SYNTAX = re.compile(r"([\\()&|=!~])")
HOST_CRASH = "Test host process crashed"
# The compilers of one run share a process, which starts once and ends 10 seconds after the last of them.
COMPILER_SERVER = (f"/shared:native-break-{os.getpid()}", "/keepalive:10")
# Symbols hold a checksum of the source, so without them equal code gives an equal library.
OUTPUT_OPTIONS = ("/debug", "/pdb:", "/embed", "/sourcelink:", "/doc:", "/refout:", "/out:", "/warnaserror")
# MSBuild calls this in every project that the test project needs, and each line it prints names one part of it.
DESCRIBE = """<Project>
  <Target Name="NativeBreakDescribe" AfterTargets="CoreCompile">
    <PropertyGroup>
      <_NativeBreak>native-break|$(MSBuildProjectFullPath)|$(TargetFramework)</_NativeBreak>
    </PropertyGroup>
    <Message Importance="high" Text="$(_NativeBreak)|frameworks|$(TargetFrameworks)" />
    <Message Importance="high" Text="$(_NativeBreak)|library|$(TargetPath)" />
    <Message Importance="high" Text="$(_NativeBreak)|output|@(IntermediateRefAssembly->'%(FullPath)')" />
    <Message Importance="high" Text="$(_NativeBreak)|output|$(TargetRefPath)" />
    <Message Importance="high" Text="$(_NativeBreak)|source|%(Compile.FullPath)" />
    <Message Importance="high" Text="$(_NativeBreak)|reference|%(ReferencePathWithRefAssemblies.FullPath)" />
  </Target>
</Project>
"""


class NotBuilt(Exception):
    """A project does not compile with the fault."""


@dataclass(eq=False)
class Project:
    """One project of a build, for one target framework."""

    path: Path
    framework: str
    frameworks: str = ""
    library: Path = None
    outputs: set = field(default_factory=set)
    sources: set = field(default_factory=set)
    references: set = field(default_factory=set)

    @property
    def name(self):
        return self.library.stem


class Graph:
    """The projects behind the built output of a test project, which is only read."""

    def __init__(self, name, run):
        project = ROOT / name / f"{Path(name).name}.csproj"
        if not project.is_file():
            raise ValueError(f"{name} is not the folder of a test project")
        self.projects = self.describe(name, project, run)
        self.tests = next(found for found in self.projects if found.path == project)
        self.folder = self.tests.library.parent
        self.order = []
        self.add_in_order(self.tests)
        for found in self.order:
            if not (self.folder / found.library.name).is_file():
                raise ValueError(f"the output of {name} has no {found.library.name}")

    @staticmethod
    def describe(name, project, run):
        """Let MSBuild list the projects, and refuse a build in which it still finds something to do."""
        targets = run / "describe.targets"
        targets.write_text(DESCRIBE, encoding="utf-8")
        # A file that is newer than the build would itself be a reason to build again.
        os.utime(targets, (0, 0))
        answer = subprocess.run(
            ["dotnet", "msbuild", str(project), "-question", "-nodeReuse:false", "-terminalLogger:off", "-noLogo",
             "-verbosity:minimal", "-t:Build", f"-p:Configuration={CONFIGURATION}",
             f"-p:CustomAfterMicrosoftCommonTargets={targets}"],
            cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if answer.returncode != 0:
            raise ValueError(f"the output of {name} is not what the tree gives now. Build it first, with "
                             f"dotnet build {name} -c {CONFIGURATION}\n{first_error(answer.stdout)}")
        found = {}
        lines = re.findall(r"native-break\|(.+?)\|(.*?)\|(\w+)\|(.*)$", answer.stdout, re.M)
        for path, framework, kind, value in lines:
            part = found.setdefault((path, framework), Project(Path(path), framework))
            if kind == "frameworks":
                part.frameworks = value
            elif value and kind == "library":
                part.library = Path(value)
                part.outputs.add(part.library)
            elif value and Path(value).is_relative_to(ROOT):
                getattr(part, f"{kind}s").add(Path(value))
        return list(found.values())

    def add_in_order(self, project):
        """List the projects that the tests are compiled with, each after the ones it refers to."""
        if project not in self.order:
            for other in self.projects:
                if other is not project and other.outputs & project.references:
                    self.add_in_order(other)
            self.order.append(project)

    def stamp(self):
        """Return what tells whether a source or the output was changed during a build."""
        paths = [*(path for project in self.order for path in project.sources), *self.folder.glob("*.dll")]
        return {path: (path.stat().st_mtime_ns, path.stat().st_size) for path in paths}

    def require_whole(self, fault):
        """Return the projects that compile the source. Refuse one without any, or with a tool of the build among them."""
        readers = [project for project in self.projects if fault.source in project.sources]
        if not readers:
            raise ValueError(f"{fault.name}: no project behind {self.tests.name} compiles {fault.file}")
        if tools := [project.name for project in readers if project not in self.order]:
            raise ValueError(f"{fault.name}: {', '.join(tools)} takes part in the build of {self.tests.name} and "
                             f"compiles {fault.file}, so this fault needs a full build")
        return readers


class Compiler:
    """The compiler call of one project, taken from MSBuild once and repeated with other sources and references."""

    def __init__(self, project, folder):
        self.project = project
        self.folder = folder
        folder.mkdir(parents=True)
        intermediate = folder / "intermediate.props"
        # Only this project moves its intermediate files. The others are read from where their build left them.
        intermediate.write_text(f"""<Project>
  <PropertyGroup Condition="'$(MSBuildProjectFullPath)' == '{project.path}'">
    <IntermediateOutputPath>{folder}/obj/</IntermediateOutputPath>
  </PropertyGroup>
</Project>
""", encoding="utf-8")
        framework = [f"-p:TargetFramework={project.framework}"] if project.frameworks else []
        answer = subprocess.run(
            ["dotnet", "msbuild", str(project.path), "-nodeReuse:false", "-t:Compile",
             f"-p:Configuration={CONFIGURATION}", *framework, "-p:BuildProjectReferences=false",
             "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true", "-p:RunAnalyzers=false",
             f"-p:CustomBeforeDirectoryBuildProps={intermediate}", "-getItem:CscCommandLineArgs",
             "-getProperty:RoslynTargetsPath"],
            cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if answer.returncode != 0:
            raise ValueError(f"MSBuild cannot describe {project.path.name}: {answer.stdout[-2000:]}")
        answer = json.loads(answer.stdout)
        self.program = Path(answer["Properties"]["RoslynTargetsPath"]) / "bincore/csc.dll"
        self.arguments = [item["Identity"] for item in answer["Items"]["CscCommandLineArgs"]
                          if not item["Identity"].startswith(OUTPUT_OPTIONS)]
        if not self.arguments:
            raise ValueError(f"MSBuild gave no compiler call for {project.path.name}")

    def compile(self, name, changed, moved):
        """Compile the project with other texts for its sources and other files for its references.

        Return the library and its reference assembly, which holds all that another project is compiled with.
        """
        folder = self.folder / name
        (folder / "reference").mkdir(parents=True)
        library, reference = folder / self.project.library.name, folder / "reference" / self.project.library.name
        arguments, maps, used = [], [], set()
        for argument in self.arguments:
            option, _, value = argument.partition(":") if argument.startswith("/") else ("", "", argument)
            alias, equals, path = value.strip('"').rpartition("=") if option == "/reference" else ("", "", value)
            path = Path(os.path.normpath(self.project.path.parent / path.strip('"')))
            if option == "/pathmap":
                maps.append(value.strip('"').rstrip(","))
            elif option == "/reference" and path in moved:
                arguments.append(f'/reference:{alias}{equals}"{moved[path]}"')
                used.add(path)
            elif not option and path in changed:
                copy = folder / path.name
                copy.write_text(changed[path], encoding="utf-8")
                arguments.append(f'"{copy}"')
                maps.append(f"{folder}/={path.parent}/")
                used.add(path)
            else:
                arguments.append(argument)
        if missed := (changed.keys() | moved.keys() & self.project.references) - used:
            raise ValueError(f"the compiler call of {self.project.name} does not name {', '.join(map(str, missed))}")
        if maps:
            arguments.append(f'/pathmap:"{",".join(maps)}"')
        response = folder / "compile.rsp"
        response.write_text("\n".join([*arguments, "/debug-", f'/out:"{library}"', f'/refout:"{reference}"']),
                            encoding="utf-8")
        result = subprocess.run(["dotnet", str(self.program), *COMPILER_SERVER, "/noconfig", f"@{response}"], text=True,
                                cwd=self.project.path.parent, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if result.returncode != 0:
            raise NotBuilt(f"{self.project.name}, {first_error(result.stdout)}")
        return library, reference


class Builder:
    """Compiles the projects of a graph, each once without a fault and again for each fault that reaches it."""

    def __init__(self, graph, folder):
        self.graph = graph
        self.folder = folder
        self.known = {}
        self.locks = {}

    def once(self, key, make):
        with self.locks.setdefault(key, threading.Lock()):
            if key not in self.known:
                self.known[key] = make()
            return self.known[key]

    def compiler(self, project):
        return self.once((project, "compiler"), lambda: Compiler(project, self.folder / project.name))

    def clean(self, project):
        def make():
            try:
                return self.compiler(project).compile(CONTROL, {}, {})
            except NotBuilt as error:
                raise ControlFailure(f"without a fault it does not build. {error}") from None

        return self.once((project, CONTROL), make)

    def clean_libraries(self):
        return {project.library.name: str(self.known[project, CONTROL][0]) for project in self.graph.order
                if (project, CONTROL) in self.known}

    def libraries(self, fault):
        """Compile the source's own projects, and each project whose references are no longer the ones of its build.

        Constants, default arguments and signatures are compiled into the projects that use them.
        """
        moved, libraries = {}, {}
        for project in self.graph.order:
            changed = {fault.source: fault.broken_text()} if fault.source in project.sources else {}
            if not changed and not project.references & moved.keys():
                continue
            clean_library, clean_reference = self.clean(project)
            library, reference = self.compiler(project).compile(fault.name, changed, moved)
            if library.read_bytes() != clean_library.read_bytes():
                libraries[project.library.name] = str(library)
            if reference.read_bytes() != clean_reference.read_bytes():
                moved.update({path: library if path == project.library else reference for path in project.outputs})
        return libraries


def build_faults(run, mine, jobs, record):
    """Compile this shard's faults. Return the folder of each test project's output and the libraries to put there."""
    built = {"folders": {}, "controls": {}, "faults": {}}
    for name in sorted({fault.project for fault in mine}):
        faults = [fault for fault in mine if fault.project == name]
        folder = run / "csharp" / Path(name).name
        folder.mkdir(parents=True)
        graph = Graph(name, folder)
        changed = dict.fromkeys(project for fault in faults for project in graph.require_whole(fault))
        before = graph.stamp()
        builder = Builder(graph, folder)

        def libraries_or_reason(fault, builder=builder):
            try:
                return builder.libraries(fault), ""
            except NotBuilt as error:
                return None, str(error)

        with ThreadPoolExecutor(max_workers=jobs) as pool:
            # MSBuild takes the longest, so it describes these projects side by side.
            list(pool.map(builder.clean, changed))
            for fault, (libraries, reason) in zip(faults, pool.map(libraries_or_reason, faults)):
                if libraries:
                    built["faults"][fault.name] = libraries
                elif reason:
                    record.add(fault.name, "not built", reason)
                else:
                    record.add(fault.name, "same code", "the compiler gave what it gives without the fault")
        if graph.stamp() != before:
            raise ValueError(f"a source or the output of {name} was changed during the build")
        built["folders"][name] = str(graph.folder)
        built["controls"][name] = builder.clean_libraries()
    return built


def matches(entry, full_name, display_name):
    return entry[1:] in display_name if entry.startswith("~") else entry == full_name


def test_filter(entries):
    """Name each entry for VSTest: a full test name, or ~ and a part of a display name."""
    def escape(text):
        return FILTER_SYNTAX.sub(r"\\\1", text)

    return "|".join(f"DisplayName~{escape(entry[1:])}" if entry.startswith("~")
                    else f"FullyQualifiedName={escape(entry)}" for entry in entries)


@dataclass(frozen=True)
class TestRun:
    """A run of some tests up to the first failure: each one's full name, display name and outcome, and how it ended."""

    rows: list
    status: int
    limit: float
    seconds: float
    output: str

    def passed(self, entry):
        return sum(matches(entry, full, display) for full, display, outcome in self.rows if outcome == "Passed")

    def ending(self, expected):
        """Return how the tests ended, given how many tests of each entry passed without a fault."""
        failed = [display for full, display, outcome in self.rows
                  if outcome == "Failed" and any(matches(entry, full, display) for entry in expected)]
        if failed:
            return "failure", failed[0]
        if self.status is None:
            return ending_of(None, self.limit)
        if HOST_CRASH in self.output:
            return "crash", HOST_CRASH
        if short := [entry for entry, count in expected.items() if self.passed(entry) < max(count, 1)]:
            return "lost", f"no result for {', '.join(short)}"
        return "passed", ""


def run_tests(folder, name, entries, scratch, limit):
    results, temporary = scratch / "results.trx", scratch / "tmp"
    temporary.mkdir(parents=True)
    settings = [] if os.environ.get("KE_NATIVE_TESTS") == "1" else [f"--Settings:{MANAGED_CODEC}"]
    started = time.monotonic()
    status, output = run_limited(
        ["dotnet", "vstest", str(folder / f"{name}.dll"), f"--TestCaseFilter:{test_filter(entries)}", *settings,
         f"--logger:trx;LogFileName={results.name}", f"--ResultsDirectory:{scratch}", "--", "xUnit.StopOnFail=true"],
        limit, cwd=folder, env={**os.environ, "TMPDIR": str(temporary), "DOTNET_CLI_UI_LANGUAGE": "en"})
    rows = []
    if results.is_file():
        document = xml.parse(results).getroot()
        methods = {}
        for definition in document.iterfind(".//t:UnitTest", TRX):
            method = definition.find("t:TestMethod", TRX)
            methods[definition.get("id")] = f"{method.get('className')}.{method.get('name')}".partition("(")[0]
        rows = [(methods[row.get("testId")], row.get("testName"), row.get("outcome"))
                for row in document.iterfind(".//t:UnitTestResult", TRX)]
    return TestRun(rows, status, limit, time.monotonic() - started, output)


def run_faults(run, mine, built, jobs, record):
    for name in sorted({fault.project for fault in mine}):
        ready = [fault for fault in mine if fault.project == name and fault.name in built["faults"]]
        if ready:
            run_project(run, name, ready, built, jobs, record)


def run_project(run, name, faults, built, jobs, record):
    output, library = Path(built["folders"][name]), Path(name).name
    copies = queue.SimpleQueue()
    for number in range(min(jobs, len(faults))):
        copy = run / f"{library}-{number}"
        clone(output, copy)
        copies.put(copy)

    def attempt(libraries, entries, limit=CONTROL_LIMIT):
        copy = copies.get()
        scratch = run / f"{copy.name}-results"
        try:
            for file, path in libraries.items():
                shutil.copyfile(path, copy / file)
            return run_tests(copy, library, entries, scratch, limit)
        finally:
            for file in libraries:
                shutil.copyfile(output / file, copy / file)
            shutil.rmtree(scratch, ignore_errors=True)
            copies.put(copy)

    entries = sorted({test for fault in faults for test in fault.tests})
    control = attempt(built["controls"][name], entries)
    ending, detail = control.ending(dict.fromkeys(entries, 1))
    if ending != "passed" or any(outcome != "Passed" for _, _, outcome in control.rows):
        raise ControlFailure(f"{name} without a fault, {ending}, {detail}\n{last_lines(control.output)}")
    record.add(f"{CONTROL} {name}", "passed", f"{len(control.rows)} tests without a fault")

    def judge(fault):
        expected = {test: control.passed(test) for test in fault.tests}
        result = attempt(built["faults"][fault.name], fault.tests, limit_for(control.seconds))
        ending, detail = result.ending(expected)
        if ending == "passed":
            return "survived", ", ".join(fault.tests)
        if ending in ("failure", fault.expect):
            return "caught", detail
        return "unclear", f"{ending}, {detail}. {last_lines(result.output, 3)}"

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for fault, answer in zip(faults, pool.map(judge, faults)):
            record.add(fault.name, *answer)
