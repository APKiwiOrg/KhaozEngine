"""Compile C# projects with a deliberate fault and run built tests on them, in a copy of the test output."""

from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import threading
import time
import xml.etree.ElementTree as xml

from native_break_faults import CONTROL, ROOT, ControlFailure
from native_break_runs import LIMIT, Trial, clone, ending_of, first_error, last_lines, prove, run_limited
from native_break_work import Workspace, stamp

CONFIGURATION = "Release"
MANAGED_CODEC = ROOT / "test-shared/ManagedImageCodec.runsettings"
HOST = Path(__file__).with_name("native_break_host.cs")
HOST_CRASH = "Test host process crashed"
# The compilers of one run share a process, which starts once and ends 10 seconds after the last of them.
COMPILER_SERVER = (f"/shared:native-break-{os.getpid()}", "/keepalive:10")
# Symbols hold a checksum of the source, so without them equal code gives an equal library.
OUTPUT_OPTIONS = ("/debug", "/pdb:", "/embed", "/sourcelink:", "/doc:", "/refout:", "/out:", "/warnaserror",
                  "/resource:", "/res:")
# MSBuild calls this in every project that the test project needs, and each line it prints names one part of it.
DESCRIBE = """<Project>
  <Target Name="NativeBreakResources" BeforeTargets="CoreCompile">
    <Message Importance="high"
             Condition="'%(_CoreCompileResourceInputs.FullPath)' != '' and '%(_CoreCompileResourceInputs.WithCulture)' != 'true'"
             Text="native-break|$(MSBuildProjectFullPath)|$(TargetFramework)|resource|%(_CoreCompileResourceInputs.FullPath)|%(_CoreCompileResourceInputs.LogicalName)|%(_CoreCompileResourceInputs.Access)" />
  </Target>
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
    resources: list = field(default_factory=list)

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
            errors = "\n".join(line for line in answer.stdout.splitlines() if "native-break|" not in line)
            target = shlex.quote(str(project.relative_to(ROOT)))
            raise ValueError(f"MSBuild could not confirm the output of {name}.\n{errors}\n"
                             f"Build with sh scripts/build-release-tests.sh {target}\n"
                             "For native tests set KhaozNativeLibPath and KhaozNativeLibraryOnly for both commands.")
        found = {}
        lines = re.findall(r"native-break\|(.+?)\|(.*?)\|(\w+)\|(.*)$", answer.stdout, re.M)
        for path, framework, kind, value in lines:
            part = found.setdefault((path, framework), Project(Path(path), framework))
            if kind == "frameworks":
                part.frameworks = value
            elif kind == "resource":
                source, logical_name, access = value.rsplit("|", 2)
                part.resources.append((Path(source), logical_name, access))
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
        for project in self.order:
            for path, _, _ in project.resources:
                if not path.is_file():
                    raise ValueError(f"{project.name} needs the missing embedded resource {path}")
                paths.append(path)
        return {path: stamp(path) for path in paths}

    def require_whole(self, fault):
        """Return the projects that compile the source. Refuse one without any, or with a tool of the build among them."""
        for project in self.projects:
            if any(path.resolve() == fault.source for path, _, _ in project.resources):
                raise ValueError(f"{fault.name}: {project.name} embeds {fault.file}, so this fault needs a full build")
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
            raise ValueError(f"MSBuild cannot describe {project.path.name}: {answer.stdout}")
        answer = json.loads(answer.stdout)
        self.program = Path(answer["Properties"]["RoslynTargetsPath"]) / "bincore/csc.dll"
        self.arguments = [item["Identity"] for item in answer["Items"]["CscCommandLineArgs"]
                          if not item["Identity"].startswith(OUTPUT_OPTIONS)]
        if not self.arguments:
            raise ValueError(f"MSBuild gave no compiler call for {project.path.name}")

    def host(self, output, folder):
        """Use the xUnit runner already in the test output, with a new host process for each invocation."""
        host = folder / "native_break_host.dll"
        references = [arg for arg in self.arguments
                      if arg.startswith("/reference:") and "microsoft.netcore.app.ref/" in arg.lower()]
        references.extend(f"/reference:{output / file}" for file in
                          ("xunit.abstractions.dll", "xunit.runner.utility.netcoreapp10.dll"))
        command = ["dotnet", str(self.program), *COMPILER_SERVER, "/noconfig", "/target:exe", f"/out:{host}",
                   *references, str(HOST)]
        subprocess.run(command, cwd=self.project.path.parent, check=True, capture_output=True, text=True)
        return str(host)

    def compile(self, name, changed, moved):
        """Compile the project with other texts for its sources and other files for its references.

        Return the library and its reference assembly, which holds all that another project is compiled with.
        """
        folder = self.folder / name
        (folder / "reference").mkdir(parents=True)
        library, reference = folder / self.project.library.name, folder / "reference" / self.project.library.name
        arguments, maps, used = [], [], set()
        roots = [item.partition("=") for arg in self.arguments if arg.startswith("/pathmap:")
                 for item in arg.partition(":")[2].strip('"').split(",") if "=" in item]
        for argument in self.arguments:
            option, _, value = argument.partition(":") if argument.startswith("/") else ("", "", argument)
            alias, equals, path = value.strip('"').rpartition("=") if option == "/reference" else ("", "", value)
            path = Path(os.path.normpath(self.project.path.parent / path.strip('"')))
            if option == "/pathmap":
                continue
            elif option == "/reference" and path in moved:
                arguments.append(f'/reference:{alias}{equals}"{moved[path]}"')
                used.add(path)
            elif not option and path in changed:
                copy = folder / path.name
                copy.write_text(changed[path], encoding="utf-8")
                arguments.append(f'"{copy}"')
                parent = f"{path.parent}/"
                mapped = next((dest + parent[len(src):] for src, _, dest in roots if parent.startswith(src)), parent)
                maps.append(f"{folder}/={mapped}")
                used.add(path)
            else:
                arguments.append(argument)
        if missed := (changed.keys() | moved.keys() & self.project.references) - used:
            raise ValueError(f"the compiler call of {self.project.name} does not name {', '.join(map(str, missed))}")
        maps.extend(src + "=" + dest for src, _, dest in roots)
        if maps:
            arguments.append(f'/pathmap:"{",".join(maps)}"')
        # Compile alone does not prepare resources. Use the inputs recorded before CoreCompile cleared them.
        for path, logical_name, access in self.project.resources:
            suffix = f",{access}" if access else ""
            arguments.append(f'/resource:"{path}","{logical_name or path.name}"{suffix}')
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

    def libraries(self, numbered):
        """Compile the source's own projects, and each project whose references are no longer the ones of its build.

        Constants, default arguments and signatures are compiled into the projects that use them.
        """
        number, fault = numbered
        moved, libraries = {}, {}
        for project in self.graph.order:
            changed = {fault.source: fault.broken_text()} if fault.source in project.sources else {}
            if not changed and not project.references & moved.keys():
                continue
            clean_library, clean_reference = self.clean(project)
            library, reference = self.compiler(project).compile(str(number), changed, moved)
            if library.read_bytes() != clean_library.read_bytes():
                libraries[project.library.name] = str(library)
            if reference.read_bytes() != clean_reference.read_bytes():
                moved.update({path: library if path == project.library else reference for path in project.outputs})
        return libraries


def build_faults(run, listed, jobs, record):
    """Compile the faults. Return the folder of each test project's output and the libraries to put there."""
    built = {"folders": {}, "controls": {}, "faults": {}, "hosts": {}}
    for index, name in enumerate(sorted({fault.project for fault in listed})):
        faults = [fault for fault in listed if fault.project == name]
        folder = run / "csharp" / str(index)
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
            built["hosts"][name] = builder.compiler(next(iter(changed))).host(graph.folder, folder)
            for fault, (libraries, reason) in zip(faults, pool.map(libraries_or_reason, enumerate(faults))):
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


def test_ending(rows, status, interrupted):
    """Classify the results of the single entry selected by the host."""
    if status is None:
        return ending_of(None, LIMIT)
    if interrupted:
        return "crash", HOST_CRASH
    if not rows:
        return "lost", "no test results"
    if status == 1:
        for _, display, outcome, reason in rows:
            if outcome == "Failed":
                return "failure", f"{display}: {reason}"
    if status or any(outcome != "Passed" for _, _, outcome, _ in rows):
        return "lost", f"exit {status}"
    return "passed", ""


def run_test(work, name, entry):
    environment = work.environment.copy()
    if os.environ.get("KE_NATIVE_TESTS") != "1":
        for item in xml.parse(MANAGED_CODEC).iterfind("./RunConfiguration/EnvironmentVariables/*"):
            environment[item.tag] = item.text
    results = work.root / "rows.json"
    folder = work.folder
    start = time.monotonic()
    status, output = run_limited(
        ["dotnet", "exec", "--depsfile", str(folder / f"{name}.deps.json"),
         "--runtimeconfig", str(folder / f"{name}.runtimeconfig.json"),
         str(folder / "native_break_host.dll"), str(folder / f"{name}.dll"), str(results), entry],
        LIMIT, cwd=folder, env=environment)
    elapsed = time.monotonic() - start
    rows = json.loads(results.read_text()) if results.exists() else []
    started = Path(f"{results}.started").exists()
    interrupted = not results.exists() and started and (status in (0, 1) or ending_of(status, LIMIT)[0] == "crash")
    ending, detail = test_ending(rows, status, interrupted)
    cases = tuple(sorted((full, display) for full, display, _, _ in rows))
    failed = tuple(sorted(display for _, display, result, _ in rows if result == "Failed"))
    if ending == "lost":
        detail = f"{detail}. {last_lines(output, 3)}"
    return Trial(ending, detail, started, cases, failed, elapsed <= LIMIT / 3)


def run_faults(run, faults, built, record):
    for project, output in built["folders"].items():
        host = Path(built["hosts"][project])
        original = host.parent / "original"
        original.mkdir()
        clone(output, original / "build")
        shutil.copyfile(host, original / "build" / host.name)
        work = Workspace(run, original)
        clean = built["controls"][project]
        for fault in faults:
            if fault.project != project or fault.name not in built["faults"]:
                continue
            changed = {**clean, **built["faults"][fault.name]}

            def attempt(entry, broken):
                work.reset(changed if broken else clean)
                return run_test(work, Path(project).name, entry)

            try:
                record.add(fault.name, *prove(fault, attempt))
            except (OSError, xml.ParseError, json.JSONDecodeError) as error:
                record.add(fault.name, "unclear", f"{', '.join(fault.tests)}, no usable test result: {error}")
