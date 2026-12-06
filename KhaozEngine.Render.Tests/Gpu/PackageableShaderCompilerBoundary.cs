using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class PackageableShaderCompilerBoundary
{
    static readonly string[] CompilerAssemblies = ["Veldrid", "Silk.NET.Shaderc", "Silk.NET.SPIRV"];
    const string FrontEndType = "KhaozEngine.Gpu.Internal.SpirvFrontEnd";

    internal static void AssertClean(string configuration)
    {
        string root = RepoRoot();
        var packages = Directory.EnumerateDirectories(root)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .Select(path => (Path: path, Project: XDocument.Load(path)))
            .Where(item => IsRuntimePackage(item.Project))
            .ToArray();
        string[] names = packages.Select(item => Path.GetFileNameWithoutExtension(item.Path)).ToArray();
        Assert.All(new[] { "KhaozEngine.Gpu", "KhaozEngine.Gpu.D3D11", "KhaozEngine.Gpu.Metal",
                "KhaozEngine.Gpu.Vulkan", "KhaozEngine.Render2D", "KhaozEngine.Render3D" },
            name => Assert.Contains(name, names));

        var offenders = new List<string>();
        foreach (var (path, project) in packages)
        {
            string name = project.Descendants("AssemblyName").FirstOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(path);
            string directory = Path.GetDirectoryName(path)!;
            string output = Path.Combine(directory, "bin", configuration);
            string[] artifacts = Directory.Exists(output)
                ? Directory.GetFiles(output, name + ".dll", SearchOption.AllDirectories)
                : [];
            if (artifacts.Length == 0)
            {
                // Selective builds omit some runtime projects. Their source still has to respect the boundary.
                offenders.AddRange(FindSourceReferences(directory).Select(file => Path.GetRelativePath(root, file)));
            }
            foreach (string artifact in artifacts)
                offenders.AddRange(FindMetadataReferences(artifact).Select(reference =>
                    $"{Path.GetRelativePath(root, artifact)} names {reference}"));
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

    static IEnumerable<string> FindMetadataReferences(string artifact)
    {
        using var file = File.OpenRead(artifact);
        using var pe = new PEReader(file);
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

    static IEnumerable<string> FindSourceReferences(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.cs"))
        {
            string source = File.ReadAllText(file);
            if (!source.Contains("Silk", StringComparison.Ordinal) && !source.Contains("Veldrid", StringComparison.Ordinal)
                && !source.Contains("SpirvFrontEnd", StringComparison.Ordinal)) continue;
            if (CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
                .Where(node => node is QualifiedNameSyntax or MemberAccessExpressionSyntax)
                .Select(node => string.Concat(node.DescendantTokens().Select(token => token.Text))
                    .Replace("global::", "", StringComparison.Ordinal))
                .Any(name => IsCompiler(name) || name == FrontEndType))
                yield return file;
        }
        foreach (string child in Directory.EnumerateDirectories(directory))
            if (Path.GetFileName(child) is not ("bin" or "obj"))
                foreach (string file in FindSourceReferences(child))
                    yield return file;
    }

    static bool IsCompiler(string name)
        => CompilerAssemblies.Any(prefix => name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal));
}
