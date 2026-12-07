using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class ShaderCompilerBoundaryTests
{
    [Theory]
    [InlineData("Silk.NET.Shaderc")]
    [InlineData("KhaozEngine.ShaderBuild")]
    public void MetadataGuardDetectsAnAliasedCompilerReference(string compilerName)
    {
        MetadataReference core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        using var compiler = Emit(compilerName, "namespace CompilerApi { public sealed class ShaderCompiler { } }", core);
        MetadataReference compilerReference = MetadataReference.CreateFromImage(compiler.ToArray());
        using var renderer = Emit("RenderAliasProbe", """
            using Bindings = CompilerApi;
            internal static class Probe
            {
                internal static System.Type Compiler => typeof(Bindings.ShaderCompiler);
            }
            """, core, compilerReference);

        Assert.Equal(compilerName, Assert.Single(PackageableShaderCompilerBoundary.FindMetadataReferences(renderer)));
    }

    [Theory]
    [InlineData("shaderc_shared.dll", "shaderc_compile_into_spv", true)]
    [InlineData("libspirv-cross-c-shared.so.0", "spvc_compiler_compile", true)]
    [InlineData("libslang-compiler.dylib", "spCreateSession", true)]
    [InlineData("d3dcompiler_47.dll", "D3DCompile", false)]
    public void MetadataGuardRejectsDirectImportsOfSourceConversionLibraries(string library, string entryPoint, bool forbidden)
    {
        MetadataReference core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        using var renderer = Emit("RenderImportProbe", $$"""
            using System.Runtime.InteropServices;
            internal static class Probe
            {
                [DllImport("{{library}}", EntryPoint = "{{entryPoint}}")]
                internal static extern int Compile();
            }
            """, core);

        string[] expected = forbidden ? [library] : [];
        Assert.Equal(expected, PackageableShaderCompilerBoundary.FindMetadataReferences(renderer));
    }

    static MemoryStream Emit(string name, string source, params MetadataReference[] references)
    {
        var assembly = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var artifact = new MemoryStream();
        var result = assembly.Emit(artifact);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        artifact.Position = 0;
        return artifact;
    }
}
