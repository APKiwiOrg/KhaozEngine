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

        VerifyPostFullscreenSignature(programId, pixelInputCount, targetCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyPostFullscreenSignature(string programId, int pixelInputCount, int targetCount)
    {
        var program = Render3DShaderBundle.Get(programId);
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);

        (string Semantic, int Index, int Register)[] varyings = [("TEXCOORD", 0, 0), ("SV_POSITION", 0, 1)];
        (string Semantic, int Index, int Register)[] targets = [("SV_TARGET", 0, 0), ("SV_TARGET", 1, 1)];
        Assert.Equal(varyings, vertex.OutputParameters.Select(Binding));
        Assert.Equal(varyings[..pixelInputCount], pixel.InputParameters.Select(Binding));
        Assert.Equal(targets[..targetCount], pixel.OutputParameters.Select(Binding));
    }

    static (string, int, int) Binding(ShaderParameterDescription parameter)
        => (parameter.SemanticName.ToUpperInvariant(), (int)parameter.SemanticIndex, (int)parameter.Register);
}
