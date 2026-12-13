"""Build real compiler and load-context substitutions against an existing packed golden host."""

import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import unittest
from xml.etree import ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from packed_gpu_assets import CellRefusal, read_json, sha256
from packed_gpu_golden_build import REFERENCE_TARGETS, RENDER, check_compile_references, write_json
from packed_gpu_golden_evidence import identity
from packed_gpu_workspace import sdk_environment, workspace

GPU = "KhaozEngine.Gpu"
HOST_PROBE = """
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

try
{
    var source = new AssemblyLoadContext("source fixture");
    if (args[0] == "early")
        source.LoadFromAssemblyPath(args[1]);

    var host = AssemblyLoadContext.Default.LoadFromAssemblyPath(
        Path.Combine(AppContext.BaseDirectory, "KhaozEngine.Render.Tests.dll"));
    RuntimeHelpers.RunModuleConstructor(host.ManifestModule.ModuleHandle);
    if (args[0] == "late")
        source.LoadFromAssemblyPath(args[1]);

    Console.WriteLine(string.Join(Environment.NewLine, AppDomain.CurrentDomain.GetAssemblies()
        .Where(module => module.GetName().Name == "KhaozEngine.Gpu").Select(module => module.Location)));
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
"""


class PackedGoldenProvenanceTests(unittest.TestCase):
    def setUp(self):
        self.expected = read_json(self.work / "evidence/expected.json")

    def command(self, args, cwd, name, env=None):
        command = [self.dotnet, *args]
        with (cwd / f"{name}.log").open("w", encoding="utf-8") as output:
            print(subprocess.list2cmdline(list(map(str, command))), file=output, flush=True)
            status = subprocess.run(command, cwd=cwd, stdout=output, stderr=subprocess.STDOUT,
                                    env={**sdk_environment(self.output / "sdk"), **(env or {})}, timeout=180).returncode
        return status

    def project(self, directory, name, *, executable=False):
        project = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
        properties = ET.SubElement(project, "PropertyGroup")
        ET.SubElement(properties, "TargetFramework").text = "net10.0"
        ET.SubElement(properties, "TreatWarningsAsErrors").text = "true"
        if executable:
            ET.SubElement(properties, "OutputType").text = "Exe"
        (directory / "NuGet.Config").write_text("<configuration><packageSources><clear /></packageSources></configuration>")
        return project, directory / f"{name}.csproj"

    def build(self, project, name):
        status = self.command(["build", project.name, "-c", "Release", "-m:1", "-v:n",
                               "-p:UseSharedCompilation=false"], project.parent, name)
        self.assertEqual(0, status, str(project.parent / f"{name}.log"))

    def compile_case(self, name, cached, source=None):
        directory = self.output / name
        directory.mkdir()
        project, path = self.project(directory, "CompileProbe")
        reference = ET.SubElement(ET.SubElement(project, "ItemGroup"), "Reference", Include=GPU)
        ET.SubElement(reference, "HintPath").text = str(cached)
        if source is not None:
            target = ET.SubElement(project, "Target", Name="SelectSourceReference",
                                   BeforeTargets="FindReferenceAssembliesForReferences")
            reference = ET.SubElement(ET.SubElement(target, "ItemGroup"), "ReferencePath",
                                      Condition=f"'%(ReferencePath.Filename)' == '{GPU}'")
            ET.SubElement(reference, "ReferenceAssembly").text = str(source)
        ET.ElementTree(project).write(path, encoding="utf-8")
        (directory / "Directory.Build.targets").write_text(REFERENCE_TARGETS)
        (directory / "Probe.cs").write_text(
            "public static class Probe { public static int Read() => (int)KhaozEngine.Gpu.GpuBackendKind.VulkanNative; }")
        self.build(path, name)
        implementation = directory / "bin/Release/net10.0" / cached.name
        self.assertEqual(sha256(cached), sha256(implementation))
        return path

    def test_real_compiler_rejects_source_reference_assembly(self):
        cached = Path(self.expected["Assemblies"][GPU]["Cache"])
        member = f"lib/net10.0/{GPU}.dll"
        package = f"{GPU}/fixture"
        assets = {"targets": {"net10.0": {package: {"compile": {member: {}}}}}}
        resolved = {package: {member: {"path": str(cached), "sha256": self.expected["Assemblies"][GPU]["Sha256"]}}}
        control = self.compile_case("compile-control", cached)
        check_compile_references(control, assets, resolved)
        source = self.compile_case("compile-source", cached, self.source_reference)
        with self.assertRaises(CellRefusal) as caught:
            check_compile_references(source, assets, resolved)
        self.assertEqual("COMPILE_REFERENCE_ORIGIN", caught.exception.reason)
        self.assertEqual("compiler", caught.exception.identifiers["stage"])
        self.assertEqual([str(self.source_reference)], caught.exception.identifiers["unexpected"])

    def test_real_process_rejects_source_loads_before_and_after_initialization(self):
        probe = self.output / "runtime-probe"
        probe.mkdir()
        project, path = self.project(probe, "Probe", executable=True)
        ET.ElementTree(project).write(path, encoding="utf-8")
        (probe / "Program.cs").write_text(HOST_PROBE)
        self.build(path, "build")

        original = Path(self.expected["Assemblies"][RENDER]["Path"]).parent
        host = self.output / "host"
        shutil.copytree(original, host)
        shutil.copyfile(probe / "bin/Release/net10.0/Probe.dll", host / "Probe.dll")
        for entry in [*self.expected["Assemblies"].values(), self.expected["Native"]]:
            entry["Path"] = str(host / Path(entry["Path"]).relative_to(original))
        expected = host / "expected.json"
        write_json(expected, self.expected)
        args = ["exec", "--runtimeconfig", host / f"{RENDER}.runtimeconfig.json", "--depsfile",
                host / f"{RENDER}.deps.json", host / "Probe.dll"]

        for mode in ("control", "early", "late"):
            with self.subTest(mode=mode):
                output = self.output / f"runtime-{mode}"
                output.mkdir()
                status = self.command([*args, mode, self.source_dll], output, "process", {
                    "KE_PACKED_GOLDEN_EXPECTED": str(expected), "KE_PACKED_GOLDEN_EVIDENCE": str(output),
                })
                print(f"Runtime {mode}: process exit {status}", flush=True)
                if mode == "control":
                    self.assertEqual(0, status)
                    self.assertTrue(identity(output, self.expected))
                    continue
                with self.assertRaises(CellRefusal) as caught:
                    identity(output, self.expected)
                self.assertEqual("IN_PROCESS_IDENTITY", caught.exception.reason)
                failure, = caught.exception.identifiers["failures"]
                self.assertEqual(("MANAGED_LOAD_IDENTITY", GPU, self.source_dll),
                                 (failure["Reason"], failure["Name"], Path(failure["Path"])))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("work", "output", "source-reference", "source-dll"):
        parser.add_argument(f"--{flag}", type=Path, required=True)
    args = parser.parse_args()
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        parser.error("dotnet SDK is required")
    PackedGoldenProvenanceTests.dotnet = Path(dotnet).resolve()
    for name, value in vars(args).items():
        setattr(PackedGoldenProvenanceTests, name, value.resolve())
    PackedGoldenProvenanceTests.output.mkdir(parents=True)
    workspace(PackedGoldenProvenanceTests.output / "sdk", PackedGoldenProvenanceTests.work)
    shutil.copyfile(args.work / "tests/global.json", args.output / "global.json")
    unittest.main(argv=[sys.argv[0]], verbosity=2)
