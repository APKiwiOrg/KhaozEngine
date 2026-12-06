using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace KhaozEngine.Tests.Gpu;

internal sealed record RuntimePackageProject(string Name, string ProjectPath, XDocument Project)
{
    internal static string RepoRoot([CallerFilePath] string source = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));

    internal static IEnumerable<RuntimePackageProject> Discover()
        => Directory.EnumerateDirectories(RepoRoot())
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .Select(path => (Path: path, Project: XDocument.Load(path)))
            .Where(item => IsRuntimePackage(item.Project))
            .Select(item => new RuntimePackageProject(
                item.Project.Descendants("AssemblyName").FirstOrDefault()?.Value
                    ?? Path.GetFileNameWithoutExtension(item.Path),
                item.Path, item.Project));

    internal string BuildOutput(string configuration)
        => Path.Combine(Path.GetDirectoryName(ProjectPath)!, "bin", configuration);

    internal string[] Assemblies(string configuration)
    {
        string output = BuildOutput(configuration);
        return Directory.Exists(output)
            ? Directory.GetFiles(output, Name + ".dll", SearchOption.AllDirectories)
            : [];
    }

    static bool IsRuntimePackage(XDocument project)
        => project.Descendants("PackageId").Any()
        && !project.Descendants("IsPackable").Any(element => element.Value == "false")
        && !project.Descendants("IncludeBuildOutput").Any(element => element.Value == "false")
        && !project.Descendants("OutputType").Any(element => element.Value is "Exe" or "WinExe");
}
