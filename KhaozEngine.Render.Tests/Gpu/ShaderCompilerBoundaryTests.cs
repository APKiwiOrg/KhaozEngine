using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class ShaderCompilerBoundaryTests
{
    [Fact]
    public void MetadataGuardDetectsAnAliasedCompilerReference()
    {
        MetadataReference core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        using var compiler = Emit("Silk.NET.Shaderc", "namespace Silk.NET.Shaderc { public sealed class Shaderc { } }", core);
        MetadataReference compilerReference = MetadataReference.CreateFromImage(compiler.ToArray());
        using var renderer = Emit("RenderAliasProbe", """
            using Bindings = Silk.NET;
            internal static class Probe
            {
                internal static System.Type Compiler => typeof(Bindings.Shaderc.Shaderc);
            }
            """, core, compilerReference);

        Assert.Equal("Silk.NET.Shaderc", Assert.Single(PackageableShaderCompilerBoundary.FindMetadataReferences(renderer)));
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
