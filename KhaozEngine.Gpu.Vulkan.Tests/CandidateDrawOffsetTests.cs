using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData("missing")]
    [InlineData("alignment")]
    [InlineData("range")]
    public void DynamicOffsetRefusalAllowsACorrectedDraw(string scenario)
    {
        const uint range = 16;
        const uint alignedOffset = 256;
        const uint bufferBytes = alignedOffset + range;
        bool dynamic = scenario != "missing";
        uint invalidOffset = scenario == "range" ? 2 * alignedOffset : 1u;
        using var device = Open();
        var factory = device.Factory;
        var program = GpuShaderBundle.FromAssembly(typeof(CandidateTests).Assembly).Get("draw-uniform");
        using var shaders = factory.CreateShaders(program);
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("tint", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment, dynamic)));
        using var constants = factory.CreateBuffer(new(bufferBytes, GpuBufferUsage.UniformBuffer));
        using var set = factory.CreateResourceSet(new(layout, new GpuBufferRange(constants, 0, range)));
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var target = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.UpdateBuffer(constants, 0, new Vector4(1, 0, 0, 1));
        commands.UpdateBuffer(constants, alignedOffset, new Vector4(0, 1, 0, 1));
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(pipeline);

        if (dynamic)
        {
            commands.SetGraphicsResourceSet(0, set, invalidOffset);
            var refusal = Assert.Throws<GpuDynamicBindingRangeException>(() => commands.Draw(3));
            Assert.Equal(0ul, refusal.RangeOffset);
            Assert.Equal((ulong)invalidOffset, refusal.DynamicOffset);
            Assert.Equal((ulong)range, refusal.RangeBytes);
            Assert.Equal(2ul * alignedOffset, refusal.SegmentStride);
            if (scenario == "alignment")
            {
                Assert.Equal(GpuDynamicBindingRefusal.OffsetMisaligned, refusal.Reason);
                Assert.Equal("dynamicUniform", refusal.ParamName);
                Assert.Equal((ulong)invalidOffset, refusal.ActualValue);
                Assert.Equal((ulong)invalidOffset, refusal.ComposedOffset);
                Assert.Equal((ulong)alignedOffset, refusal.AlignmentBytes);
                Assert.Equal(0ul, refusal.RingBase);
                Assert.Equal(0u, refusal.Set);
                Assert.Equal(0u, refusal.Binding);
            }
            else
            {
                Assert.Equal(GpuDynamicBindingRefusal.WindowOutsideSegment, refusal.Reason);
                Assert.Equal("range", refusal.ParamName);
                Assert.Equal((ulong)range, refusal.ActualValue);
            }
        }
        else
        {
            var refusal = Assert.Throws<GpuDynamicBindingException>(() => commands.SetGraphicsResourceSet(0, set, alignedOffset));
            Assert.Equal(GpuDynamicBindingRefusal.DynamicElementMissing, refusal.Reason);
            Assert.Equal("dynamicOffset", refusal.ParamName);
            Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
            Assert.Equal(0u, refusal.Set);
            Assert.Equal(alignedOffset, refusal.DynamicOffset);
        }

        commands.SetGraphicsResourceSet(0, set, dynamic ? alignedOffset : 0);
        commands.Draw(3);
        commands.End();
        device.Submit(commands);
        byte[] expected = dynamic ? [0, 255, 0, 255] : [255, 0, 0, 255];
        Assert.Equal(expected, GpuReadback.ToRgba(device, target, 1, 1));
        AssertValidated(device);
    }
}
