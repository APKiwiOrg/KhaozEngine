using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Vortice.D3DCompiler;
using Vortice.Direct3D11.Shader;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [OutlineFxcTheory, MemberData(nameof(OutlineShaderBundleTests.Keys), MemberType = typeof(OutlineShaderBundleTests))]
    public void BundledOutlineLinksFxcVaryingsAndTargets(string id, string variant)
    {
        if (OperatingSystem.IsWindows())
            VerifyOutlineFxcLinkage(id, variant);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyOutlineFxcLinkage(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        var route = OutlineShaderFixtures.Find(id, variant);
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);

        Assert.Equal(Enumerable.Range(0, route.VertexInputs), vertex.InputParameters.Select(Binding)
            .Where(input => input.Item1 == "TEXCOORD").Select(input => input.Item2));
        var pixelInputs = pixel.InputParameters.Select(Binding).ToArray();
        bool writesDepth = id.EndsWith("-visible", StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(0, route.FragmentVaryings), pixelInputs
            .Where(input => input.Item1 == "TEXCOORD").Select(input => input.Item2));
        Assert.Equal(writesDepth, pixelInputs.Any(input => input.Item1 == "SV_POSITION"));
        Assert.Equal(vertex.OutputParameters.Select(Binding).Take(pixelInputs.Length), pixelInputs);

        var pixelOutputs = pixel.OutputParameters.Select(Binding).ToArray();
        int colorTargets = id switch
        {
            "outline.silhouette" => variant.Length == 0 ? 3 : 4,
            "outline.silhouette-motion" => variant.Length == 0 ? 4 : 5,
            _ => writesDepth ? 2 : 1,
        };
        Assert.Equal(Enumerable.Range(0, colorTargets), pixelOutputs
            .Where(output => output.Item1 == "SV_TARGET").Select(output => output.Item2));
        Assert.Equal(writesDepth, pixelOutputs.Any(output => output.Item1 == "SV_DEPTH"));
    }

    sealed class OutlineFxcTheoryAttribute : TheoryAttribute
    {
        public OutlineFxcTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "FXC runs on Windows.";
        }
    }
}
