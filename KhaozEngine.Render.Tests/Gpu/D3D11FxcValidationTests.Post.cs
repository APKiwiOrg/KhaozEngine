using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Vortice.D3DCompiler;
using Vortice.Direct3D11.Shader;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [Theory]
    [InlineData(PostProgramIds.TransitionSolid, 0, 1)]
    [InlineData(PostProgramIds.TransitionCrossfade, 1, 1)]
    [InlineData(PostProgramIds.MotionVectorsView, 1, 1)]
    [InlineData(PostProgramIds.Palette, 2, 1)]
    [InlineData(PostProgramIds.EdgeTemporal, 2, 2)]
    public void Post_program_links_FXC_varyings_and_targets(string programId, int pixelInputCount, int targetCount)
    {
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        VerifyFullscreenSignature(programId, "", pixelInputCount, targetCount);
    }

    public static TheoryData<string, string, int, int> OrdinaryTemporalSignatures()
    {
        var cases = new TheoryData<string, string, int, int>();
        foreach (string variant in new[] { "checked", "certified" })
        {
            cases.Add("temporal.resolve", variant, 2, 2);
            cases.Add("temporal.accumulate", variant, 2, 2);
            cases.Add("temporal.accumulate-display", variant, 2, 2);
            cases.Add("temporal.debug", variant, 1, 1);
            cases.Add("temporal.probe", variant, 1, 1);
        }
        cases.Add("temporal.prepare", "", 2, 5);
        cases.Add("temporal.depth-store", "", 2, 1);
        cases.Add("temporal.sharpen", "", 1, 1);
        return cases;
    }

    [Theory, MemberData(nameof(OrdinaryTemporalSignatures))]
    public void Temporal_program_links_FXC_varyings_and_targets(string programId, string variant,
        int pixelInputCount, int targetCount)
    {
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        VerifyFullscreenSignature(programId, variant, pixelInputCount, targetCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyFullscreenSignature(string programId, string variant, int pixelInputCount, int targetCount)
    {
        var program = Render3DShaderBundle.Get(programId, variant);
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);

        (string Semantic, int Index, int Register)[] varyings = [("TEXCOORD", 0, 0), ("SV_POSITION", 0, 1)];
        Assert.Equal(varyings, vertex.OutputParameters.Select(Binding));
        Assert.Equal(varyings[..pixelInputCount], pixel.InputParameters.Select(Binding));
        Assert.Equal(Enumerable.Range(0, targetCount).Select(i => ("SV_TARGET", i, i)), pixel.OutputParameters.Select(Binding));
    }

    static (string, int, int) Binding(ShaderParameterDescription parameter)
        => (parameter.SemanticName.ToUpperInvariant(), (int)parameter.SemanticIndex, (int)parameter.Register);
}
