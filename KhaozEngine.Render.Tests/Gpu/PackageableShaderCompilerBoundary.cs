using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class PackageableShaderCompilerBoundary
{
    static readonly string[] CompilerAssemblies =
        ["Veldrid", "Silk.NET.Shaderc", "Silk.NET.SPIRV", "KhaozEngine.ShaderBuild"];
    static readonly string[] NativeCompilerFamilies =
        ["shaderc", "spirv-cross", "spirv_cross", "glslang", "slang", "slangc"];
    static readonly string[] RequiredRuntimeAssemblies =
        ["KhaozEngine.Gpu", "KhaozEngine.Gpu.D3D11", "KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan",
            "KhaozEngine.Render2D", "KhaozEngine.Render3D"];
    const string FrontEndType = "KhaozEngine.Gpu.Internal.SpirvFrontEnd";

    internal static void AssertClean(string configuration, bool fullSolution)
    {
        string root = RuntimePackageProject.RepoRoot();
        var packages = RuntimePackageProject.Discover().ToArray();
        string[] names = packages.Select(package => package.Name).ToArray();
        Assert.All(RequiredRuntimeAssemblies, name => Assert.Contains(name, names));

        string defaultFramework = XDocument.Load(Path.Combine(root, "Directory.Build.props"))
            .Descendants("TargetFramework").First().Value;
        var offenders = new List<string>();
        foreach (var package in packages)
        {
            string name = package.Name;
            string output = package.BuildOutput(configuration);
            string[] artifacts = package.Assemblies(configuration);
            if (fullSolution)
            {
                foreach (string framework in TargetFrameworks(package.Project, defaultFramework))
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

        var importedLibraries = metadata.MethodDefinitions
            .Select(handle => metadata.GetMethodDefinition(handle).GetImport().Module)
            .Where(handle => !handle.IsNil)
            .Select(handle => metadata.GetString(metadata.GetModuleReference(handle).Name))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string library in importedLibraries)
        {
            if (IsNativeCompiler(library)) yield return library;
        }
    }

    static bool IsCompiler(string name)
        => CompilerAssemblies.Any(prefix => name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase));

    static bool IsNativeCompiler(string library)
    {
        string name = Path.GetFileName(library.Replace('\\', '/')).ToLowerInvariant();
        if (name.StartsWith("lib", StringComparison.Ordinal)) name = name[3..];
        return NativeCompilerFamilies.Any(family => name == family || name.StartsWith(family + ".", StringComparison.Ordinal)
            || name.StartsWith(family + "-", StringComparison.Ordinal) || name.StartsWith(family + "_", StringComparison.Ordinal));
    }
}
