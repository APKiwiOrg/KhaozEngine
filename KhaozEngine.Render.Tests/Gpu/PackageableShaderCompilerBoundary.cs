using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class PackageableShaderCompilerBoundary
{
    static readonly string[] CompilerAssemblies =
        ["Veldrid", "Silk.NET.Shaderc", "Silk.NET.SPIRV", "KhaozEngine.ShaderBuild"];
    static readonly string[] RequiredRuntimeAssemblies =
        ["KhaozEngine.Gpu", "KhaozEngine.Gpu.D3D11", "KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan",
            "KhaozEngine.Render2D", "KhaozEngine.Render3D"];
    const string FrontEndType = "KhaozEngine.Gpu.Internal.SpirvFrontEnd";

    internal static void AssertClean(string configuration, bool fullSolution)
    {
        string root = RepoRoot();
        var packages = Directory.EnumerateDirectories(root)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .Select(path => (Path: path, Project: XDocument.Load(path)))
            .Where(item => IsRuntimePackage(item.Project))
            .ToArray();
        string[] names = packages.Select(item => Path.GetFileNameWithoutExtension(item.Path)).ToArray();
        Assert.All(RequiredRuntimeAssemblies, name => Assert.Contains(name, names));

        string defaultFramework = XDocument.Load(Path.Combine(root, "Directory.Build.props"))
            .Descendants("TargetFramework").First().Value;
        var offenders = new List<string>();
        foreach (var (path, project) in packages)
        {
            string name = project.Descendants("AssemblyName").FirstOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(path);
            string directory = Path.GetDirectoryName(path)!;
            string output = Path.Combine(directory, "bin", configuration);
            string[] artifacts = Directory.Exists(output)
                ? Directory.GetFiles(output, name + ".dll", SearchOption.AllDirectories)
                : [];
            if (fullSolution)
            {
                foreach (string framework in TargetFrameworks(project, defaultFramework))
                    if (!File.Exists(Path.Combine(output, framework, name + ".dll")))
                        offenders.Add($"{name} has no {configuration}/{framework} assembly. Build the complete solution for the package boundary check.");
            }
            else if (artifacts.Length == 0)
            {
                string local = Path.Combine(AppContext.BaseDirectory, name + ".dll");
                if (File.Exists(local))
                    artifacts = [local];
                else if (RequiredRuntimeAssemblies.Contains(name, StringComparer.Ordinal))
                    offenders.Add($"{name} has no {configuration} assembly for the render package boundary check.");
            }
            foreach (string artifact in artifacts)
            {
                using var stream = File.OpenRead(artifact);
                offenders.AddRange(FindMetadataReferences(stream)
                    .Select(reference => $"{Path.GetRelativePath(root, artifact)} names {reference}"));
            }
        }
        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    static string RepoRoot([CallerFilePath] string source = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));

    static bool IsRuntimePackage(XDocument project)
        => project.Descendants("PackageId").Any()
        && !project.Descendants("IsPackable").Any(element => element.Value == "false")
        && !project.Descendants("IncludeBuildOutput").Any(element => element.Value == "false")
        && !project.Descendants("OutputType").Any(element => element.Value is "Exe" or "WinExe");

    static string[] TargetFrameworks(XDocument project, string defaultFramework)
        => (project.Descendants("TargetFrameworks").FirstOrDefault()?.Value
            ?? project.Descendants("TargetFramework").FirstOrDefault()?.Value
            ?? defaultFramework).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    internal static IEnumerable<string> FindMetadataReferences(Stream artifact)
    {
        using var pe = new PEReader(artifact, PEStreamOptions.LeaveOpen);
        MetadataReader metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.AssemblyReferences)
        {
            string name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
            if (IsCompiler(name)) yield return name;
        }
        foreach (var handle in metadata.TypeDefinitions)
        {
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            if (metadata.GetString(type.Name) == "SpirvFrontEnd"
                && metadata.GetString(type.Namespace) == "KhaozEngine.Gpu.Internal")
                yield return FrontEndType;
        }
    }

    static bool IsCompiler(string name)
        => CompilerAssemblies.Any(prefix => name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase));
}
