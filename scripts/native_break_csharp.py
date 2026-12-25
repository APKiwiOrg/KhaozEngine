"""Compile a C# project with a deliberate fault and run built tests on that library, in a copy of their output."""

from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import queue
import re
import shutil
import subprocess
import time
import xml.etree.ElementTree as xml

from native_break_faults import CONTROL, ROOT, ControlFailure
from native_break_runs import CONTROL_LIMIT, clone, first_error, last_lines, limit_for, run_limited

CONFIGURATION = "Release"
MANAGED_CODEC = ROOT / "test-shared/ManagedImageCodec.runsettings"
TRX = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
FILTER_SYNTAX = re.compile(r"([\\()&|=!~])")
# Symbols hold a checksum of the source, so without them equal code gives an equal library.
OUTPUT_OPTIONS = ("/debug", "/pdb:", "/embed", "/sourcelink:", "/doc:", "/refout:", "/out:", "/warnaserror")


def project_of(path):
    """Return the project file in the nearest folder above the path that has one."""
    for folder in path.parents:
        projects = list(folder.glob("*.csproj"))
        if len(projects) == 1:
            return projects[0]
        if projects or folder == ROOT:
            break
    raise ValueError(f"{path.relative_to(ROOT)} does not belong to one C# project")


class TestOutput:
    """The built output of a test project, which is only read."""

    def __init__(self, name):
        found = list((ROOT / name / "bin" / CONFIGURATION).glob(f"*/{name}.dll"))
        if len(found) != 1:
            raise ValueError(f"{name} has {len(found)} built {CONFIGURATION} outputs. Build it first")
        self.name = name
        self.folder = found[0].parent

    def require_current(self, project):
        for folder in (ROOT / self.name, project.parent):
            library = self.folder / f"{folder.name}.dll"
            newer = [path for path in folder.rglob("*.cs") if "obj" not in path.relative_to(folder).parts
                     and path.stat().st_mtime > library.stat().st_mtime]
            if newer:
                raise ValueError(f"{newer[0].relative_to(ROOT)} is newer than {library.name} in the output of "
                                 f"{self.name}. Build it first")


class Compiler:
    """The compiler call of one project, taken from MSBuild once and repeated with another source."""

    def __init__(self, project, folder):
        self.project = project
        self.folder = folder
        folder.mkdir(parents=True, exist_ok=True)
        intermediate = folder / "intermediate.props"
        # Only this project moves its intermediate files. The others are read from where their build left them.
        intermediate.write_text(f"""<Project>
  <PropertyGroup Condition="'$(MSBuildProjectFullPath)' == '{project}'">
    <IntermediateOutputPath>{folder}/obj/</IntermediateOutputPath>
  </PropertyGroup>
</Project>
""", encoding="utf-8")
        answer = subprocess.run(
            ["dotnet", "msbuild", str(project), "-nodeReuse:false", "-t:Compile", f"-p:Configuration={CONFIGURATION}",
             "-p:BuildProjectReferences=false", "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true",
             "-p:RunAnalyzers=false", f"-p:CustomBeforeDirectoryBuildProps={intermediate}",
             "-getItem:CscCommandLineArgs", "-getProperty:RoslynTargetsPath,TargetFileName"],
            cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if answer.returncode != 0:
            raise ValueError(f"MSBuild cannot describe {project.name}: {answer.stdout[-2000:]}")
        answer = json.loads(answer.stdout)
        self.library = answer["Properties"]["TargetFileName"]
        self.compiler = Path(answer["Properties"]["RoslynTargetsPath"]) / "bincore/csc.dll"
        self.arguments = [item["Identity"] for item in answer["Items"]["CscCommandLineArgs"]
                          if not item["Identity"].startswith(OUTPUT_OPTIONS)]
        if not self.arguments:
            raise ValueError(f"MSBuild gave no compiler call for {project.name}")

    def compile(self, name, source, text):
        """Compile the project with the text in place of the source. Return the library, or None and the errors."""
        folder = self.folder / name
        folder.mkdir(parents=True, exist_ok=True)
        copy = folder / source.name
        copy.write_text(text, encoding="utf-8")
        arguments = []
        for argument in self.arguments:
            if not argument.startswith("/") and (self.project.parent / argument).resolve() == source:
                arguments.append(f'"{copy}"')
            elif argument.startswith("/pathmap:"):
                known = argument.removeprefix("/pathmap:").strip('"').rstrip(",")
                arguments.append(f'/pathmap:"{known},{folder}/={source.parent}/"')
            else:
                arguments.append(argument)
        if f'"{copy}"' not in arguments:
            return None, f"{self.project.name} does not compile {source.name}"
        library = folder / self.library
        response = folder / "compile.rsp"
        response.write_text("\n".join([*arguments, "/debug-", f'/out:"{library}"']), encoding="utf-8")
        result = subprocess.run(["dotnet", str(self.compiler), "/noconfig", f"@{response}"], cwd=self.project.parent,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        return (library, "") if result.returncode == 0 else (None, result.stdout)


def matches(entry, full_name, display_name):
    return entry[1:] in display_name if entry.startswith("~") else entry == full_name


def test_filter(entries):
    """Name each entry for VSTest: a full test name, or ~ and a part of a display name."""
    def escape(text):
        return FILTER_SYNTAX.sub(r"\\\1", text)

    return "|".join(f"DisplayName~{escape(entry[1:])}" if entry.startswith("~")
                    else f"FullyQualifiedName={escape(entry)}" for entry in entries)


def run_tests(folder, name, entries, results, limit):
    """Run the tests up to the first failure. Return the full name, display name and outcome of each and the output.

    The tests are None when the run did not end within the limit.
    """
    results.unlink(missing_ok=True)
    settings = [] if os.environ.get("KE_NATIVE_TESTS") == "1" else [f"--Settings:{MANAGED_CODEC}"]
    status, output = run_limited(
        ["dotnet", "vstest", str(folder / f"{name}.dll"), f"--TestCaseFilter:{test_filter(entries)}", *settings,
         f"--logger:trx;LogFileName={results.name}", f"--ResultsDirectory:{results.parent}", "--",
         "xUnit.StopOnFail=true"],
        limit, cwd=folder)
    if status is None:
        return None, output
    if not results.is_file():
        return [], output
    document = xml.parse(results).getroot()
    methods = {}
    for definition in document.iterfind(".//t:UnitTest", TRX):
        method = definition.find("t:TestMethod", TRX)
        methods[definition.get("id")] = f"{method.get('className')}.{method.get('name')}".partition("(")[0]
    return [(methods[row.get("testId")], row.get("testName"), row.get("outcome"))
            for row in document.iterfind(".//t:UnitTestResult", TRX)], output


def build_faults(run, mine, jobs, record):
    """Compile this shard's faults. Return each library, and each project's library without a fault."""
    built, compilers = {}, {}
    for fault in mine:
        project = project_of(fault.source)
        TestOutput(fault.project).require_current(project)
        if project not in compilers:
            compilers[project] = Compiler(project, run / "csharp" / project.stem)
            library, errors = compilers[project].compile(CONTROL, fault.source, fault.text())
            if library is None:
                raise ControlFailure(f"{project.name} does not build without a fault. {first_error(errors)}")
            built[f"{CONTROL} {project.stem}"] = str(library)

    def compile_fault(fault):
        return compilers[project_of(fault.source)].compile(fault.name, fault.source, fault.broken_text())

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for fault, (library, errors) in zip(mine, pool.map(compile_fault, mine)):
            control = Path(built[f"{CONTROL} {project_of(fault.source).stem}"])
            if library is None:
                record.add(fault.name, "not built", first_error(errors))
            elif library.read_bytes() == control.read_bytes():
                record.add(fault.name, "same library", "the compiler gave what it gives without the fault")
            else:
                built[fault.name] = str(library)
    return built


def run_faults(run, mine, built, jobs, record):
    for name in sorted({fault.project for fault in mine}):
        ready = [fault for fault in mine if fault.project == name and fault.name in built]
        run_project(run, name, ready, built, jobs, record)


def run_project(run, name, faults, built, jobs, record):
    output = TestOutput(name)
    copies = queue.SimpleQueue()
    for number in range(min(jobs, len(faults))):
        copy = run / f"{name}-{number}"
        clone(output.folder, copy)
        copies.put(copy)

    def attempt(library, entries, limit=CONTROL_LIMIT):
        copy = copies.get()
        try:
            shutil.copyfile(library, copy / library.name)
            rows, text = run_tests(copy, name, entries, run / f"{copy.name}.trx", limit)
            shutil.copyfile(output.folder / library.name, copy / library.name)
            return rows, text, [entry for entry in entries if not any(matches(entry, *row[:2]) for row in rows or [])]
        finally:
            copies.put(copy)

    projects, seconds = {}, {}
    for fault in faults:
        projects.setdefault(project_of(fault.source).stem, set()).update(fault.tests)
    for project, entries in sorted(projects.items()):
        started = time.monotonic()
        rows, text, absent = attempt(Path(built[f"{CONTROL} {project}"]), sorted(entries))
        if rows is None:
            raise ControlFailure(f"with {project} as it is, no end in {CONTROL_LIMIT} s\n{last_lines(text)}")
        seconds[project] = time.monotonic() - started
        failed = [display for _, display, outcome in rows if outcome != "Passed"]
        if failed or absent:
            raise ControlFailure(f"with {project} as it is, not passed: {', '.join(failed) or 'none'}, "
                                 f"not found: {', '.join(absent) or 'none'}\n{last_lines(text)}")
        record.add(f"{CONTROL} {project}", "passed", f"{len(rows)} tests of {name} without a fault")

    def judge(fault):
        limit = limit_for(seconds[project_of(fault.source).stem])
        rows, text, absent = attempt(Path(built[fault.name]), fault.tests, limit)
        if rows is None:
            return "caught", f"no end in {limit:.0f} s"
        failed = [display for _, display, outcome in rows if outcome == "Failed"]
        if failed:
            return "caught", failed[0]
        if absent:
            return "host stopped", f"not every test has run. {last_lines(text, 3)}"
        return "survived", ", ".join(fault.tests)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for fault, answer in zip(faults, pool.map(judge, faults)):
            record.add(fault.name, *answer)
