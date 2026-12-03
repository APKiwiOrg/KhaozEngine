using System;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalVisibilitySlangMathGpuTests(ITestOutputHelper output)
{
    [GpuTheory]
    [InlineData(0.916015625f, 1.234567f, 0.157f, 0.500244140625f, 2048, 0.25f)]
    [InlineData(0.21875f, 2.113f, 0.182f, -0.000030517578125f, 2048, -0.25f)]
    [InlineData(0.6875f, 1.724f, 0.042f, 0.125f, 2048, float.Epsilon)]
    public void SlangMathKeepsLockRoundingHalfPackingAndBinadeBits(float value, float motion, float reactive,
        float edge, int column, float jitter)
    {
        GpuShaderProgram program = TemporalVisibilityProbePrograms.Program("math");
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        var factory = device.Factory;
        using var uniforms = factory.CreateBuffer(new GpuBufferDescription(32, GpuBufferUsage.UniformBuffer));
        device.UpdateBuffer<float>(uniforms, 0, [value, motion, reactive, edge, 1707f, column, jitter, 0f]);
        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Probe", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
        using var resources = factory.CreateResourceSet(new GpuResourceSetDescription(layout, uniforms));
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R32G32B32A32Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(program);
        float[] actual = Draw(shaders);
        float expectedMoment = value * motion;
        if (device.Backend == GpuBackendKind.MetalNative)
        {
            using var legacy = factory.CreateShadersFromSpirv(TemporalVisibilityFrozenDClosure.FullscreenVertex,
                LegacyMetalMoment);
            float[] reference = Draw(legacy);
            Assert.Equal(1.0f, reference[3]);
            expectedMoment = reference[2];
            Assert.NotEqual(value * motion, expectedMoment);
        }
        float expectedLock = TemporalResolveMath.ReleaseLock(value, motion, reactive, edge);
        float expectedPacked = MathF.Abs(edge) < 0.00006103515625f ? MathF.CopySign(0f, edge) : (float)(Half)edge;
        output.WriteLine($"{device.Backend} on {device.Capabilities.DeviceName}, column {column}, jitter {jitter:R}");
        Assert.Equal(BitConverter.SingleToUInt32Bits(expectedLock), BitConverter.SingleToUInt32Bits(actual[0]));
        Assert.Equal(BitConverter.SingleToUInt32Bits(expectedPacked), BitConverter.SingleToUInt32Bits(actual[1]));
        Assert.Equal(BitConverter.SingleToUInt32Bits(expectedMoment), BitConverter.SingleToUInt32Bits(actual[2]));
        Assert.Equal(TemporalVisibilityFastPath.SlowForBinade(column, jitter), actual[3] > 0.5f);

        float[] Draw(IGpuShaderSet shaderSet)
        {
            using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendAttachments = [GpuBlendAttachment.OverrideBlend],
                DepthStencil = GpuDepthStencilState.Disabled,
                Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = [layout],
                ShaderSet = shaderSet,
                VertexLayouts = [],
                Outputs = framebuffer.Outputs,
            });
            using var commands = factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(TemporalVisibilitySlangMathGpuTests)))
            {
                commands.SetFramebuffer(framebuffer);
                commands.ClearColorTarget(0, new Color(-1f, -1f, -1f, -1f));
                commands.SetPipeline(pipeline);
                commands.SetGraphicsResourceSet(0, resources);
                commands.Draw(3);
            }
            device.Submit(commands);
            device.WaitForIdle();
            return TemporalTextureIo.Read(device, target);
        }
    }

    const string LegacyMetalMoment = """
        #version 450
        #extension GL_EXT_shader_explicit_arithmetic_types_float16 : require
        layout(set=0, binding=0) uniform Probe { vec4 testValues; vec4 dimensions; };
        layout(location=0) out vec4 result;
        void main() {
            float16_t moment = float16_t(testValues.x) * float16_t(testValues.y);
            result = vec4(0.0, 0.0, float(moment), 1.0);
        }
        """;
}
