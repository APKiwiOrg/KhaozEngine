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
    [Fact]
    public void Temporal_outline_links_FXC_varyings_and_writes_both_targets()
    {
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        VerifyTemporalOutlineSignature();
    }

    [Theory]
    [InlineData(PostProgramIds.TransitionSolid, false)]
    [InlineData(PostProgramIds.TransitionCrossfade, true)]
    [InlineData(PostProgramIds.MotionVectorsView, true)]
    public void Transition_and_motion_view_link_FXC_varyings(string programId, bool readsUv)
    {
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        VerifyPostFullscreenSignature(programId, readsUv);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyPostFullscreenSignature(string programId, bool readsUv)
    {
        var program = Render3DShaderBundle.Get(programId);
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);

        (string Semantic, int Index, int Register)[] varyings = [("TEXCOORD", 0, 0), ("SV_POSITION", 0, 1)];
        Assert.Equal(varyings, vertex.OutputParameters.Select(Binding));
        Assert.Equal(readsUv ? varyings[..1] : [], pixel.InputParameters.Select(Binding));
        Assert.Equal(("SV_TARGET", 0, 0), Binding(Assert.Single(pixel.OutputParameters)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyTemporalOutlineSignature()
    {
        var program = Render3DShaderBundle.Get(PostProgramIds.EdgeTemporal);
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);

        (string Semantic, int Index, int Register)[] varyings = [("TEXCOORD", 0, 0), ("SV_POSITION", 0, 1)];
        Assert.Equal(varyings, vertex.OutputParameters.Select(Binding));
        Assert.Equal(varyings, pixel.InputParameters.Select(Binding));
        Assert.Equal(new[] { ("SV_TARGET", 0, 0), ("SV_TARGET", 1, 1) }, pixel.OutputParameters.Select(Binding));
    }

    static (string, int, int) Binding(ShaderParameterDescription parameter)
        => (parameter.SemanticName.ToUpperInvariant(), (int)parameter.SemanticIndex, (int)parameter.Register);
}
