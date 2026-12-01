using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.TestKit;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class FoliageNativeMutationGpuTests
{
    [FoliageD3D11GpuTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExactReadbackDetectsChangedFoliageVertexInputsOrShiver(bool swapInputs)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        Assert.Equal(GpuBackendKind.Direct3D11Native, context.GpuDevice.Backend);
        bool patched = false;
        using var changed = new ShaderOverrideGpuDevice(context.GpuDevice, static source => source, programRewrite: program =>
        {
            if (program.Id is not ("foliage.opaque" or "foliage.opaque-motion")) return program;
            var source = program.Vertex;
            string hlsl = source.Hlsl.ReplaceLineEndings("\n");
            string mutated = swapInputs ? SwapGeometryInputs(hlsl) : ChangeShiverArithmetic(hlsl);
            Assert.NotEqual(hlsl, mutated);
            patched = true;
            var vertex = new GpuShaderStageCode(source.EntryPoint, source.Spirv, source.Msl, mutated);
            return new GpuShaderProgram(program.Id, program.Variant, program.VertexPreciseMath,
                vertex, program.Fragment, program.Bindings);
        });

        byte[][] original = FoliageCutPixelIdentityGpuTests.Render(context.GpuDevice);
        byte[][] mutatedFrames = FoliageCutPixelIdentityGpuTests.Render(changed, requireCoverage: !swapInputs);
        Assert.True(patched);
        int slot = swapInputs ? 2 : 3;
        Assert.Contains(Enumerable.Range(1, 3), frame =>
        {
            int image = frame * 11 + slot;
            return !original[image].AsSpan().SequenceEqual(mutatedFrames[image]);
        });
    }

    static string SwapGeometryInputs(string hlsl)
    {
        const string entry = "vertexMain(FoliageVertex_0 input_0)\n{";
        const string swap = "\n    float3 originalPosition = input_0.position_1;\n"
            + "    input_0.position_1 = input_0.normal_1;\n"
            + "    input_0.normal_1 = originalPosition;";
        return hlsl.Replace(entry, entry + swap, StringComparison.Ordinal);
    }

    static string ChangeShiverArithmetic(string hlsl) =>
        hlsl.Replace("windTime_0 * 14.0f", "windTime_0 * 41.0f", StringComparison.Ordinal);
}

public sealed class FoliageD3D11GpuTheoryAttribute : TheoryAttribute
{
    public FoliageD3D11GpuTheoryAttribute()
    {
        Skip = GpuTestGate.SkipReason();
        if (Skip is null && GpuTestGate.BackendName != "direct3d11-native")
            Skip = "These mutations target the bundled HLSL compiled by Direct3D 11.";
    }
}
