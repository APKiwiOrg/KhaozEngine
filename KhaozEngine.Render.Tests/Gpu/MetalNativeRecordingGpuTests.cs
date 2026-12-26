using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalNativeRecordingGpuTests
{
    const int Extent = 16;
    const GpuPixelFormat Format = GpuPixelFormat.R8G8B8A8UNorm;

    [MetalCandidateTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ManagedDrawUsesItsOwnScissorAfterFramebufferRebind(bool recordNatively, bool managedScissor)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(
            Extent, Extent, Format, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(FullscreenRed());
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: true, scissorTestEnabled: managedScissor),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = new(null, Format),
        });
        using var list = factory.CreateCommandList();

        using (GpuRecording.Open(device, list, nameof(ManagedDrawUsesItsOwnScissorAfterFramebufferRebind)))
        {
            list.SetFramebuffer(framebuffer);
            list.ClearColorTarget(0, new Color(0, 0, 0, 1));

            if (recordNatively)
            {
                const string command = nameof(ManagedDrawUsesItsOwnScissorAfterFramebufferRebind);
                NativeGpuRecording.BindFramebufferAndSetScissor(((CppMetalDevice)device).RequireHandle(),
                    ((CppMetalCommands)list).RequireHandle(command), ((CppMetalFramebuffer)framebuffer).RequireHandle(command),
                    (0, 0, 5, 7));
                (list as IGpuCommandListNativeRecording)?.AfterNativeRecording();
            }

            list.SetFramebuffer(framebuffer);
            list.SetPipeline(pipeline);
            if (managedScissor) list.SetScissorRect(0, 9, 7, 4, 5);
            list.Draw(3);
        }
        device.Submit(list);

        byte[] rgba = GpuReadback.ToRgba(device, target, Extent, Extent);
        var expectedRed = new byte[Extent * Extent];
        var actualRed = new byte[Extent * Extent];
        for (int y = 0; y < Extent; y++)
        for (int x = 0; x < Extent; x++)
        {
            int pixel = y * Extent + x;
            bool drawn = !managedScissor || (x >= 9 && x < 13 && y >= 7 && y < 12);
            expectedRed[pixel] = drawn ? byte.MaxValue : (byte)0;
            actualRed[pixel] = rgba[pixel * 4];
        }
        Assert.Equal(expectedRed, actualRed);
    }

    [MetalCandidateFact]
    public void AManagedBindReplacesThePipelineThatNativeCodeBound()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, Format, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(FullscreenRed());
        IGpuPipeline Pipeline(GpuFaceCull cull) => factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(cull, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = new(null, Format),
        });
        using var managed = Pipeline(GpuFaceCull.None);
        using var front = Pipeline(GpuFaceCull.Front);
        using var back = Pipeline(GpuFaceCull.Back);
        using var list = factory.CreateCommandList();

        // One of the two culling pipelines draws nothing, so a bind that never reached the list leaves the clear.
        foreach (var native in new[] { front, back })
        {
            const string command = nameof(AManagedBindReplacesThePipelineThatNativeCodeBound);
            using (GpuRecording.Open(device, list, command))
            {
                list.SetFramebuffer(framebuffer);
                list.ClearColorTarget(0, new Color(0, 0, 0, 1));
                list.SetPipeline(managed);
                NativeGpuRecording.BindPipeline(((CppMetalDevice)device).RequireHandle(),
                    ((CppMetalCommands)list).RequireHandle(command), ((CppMetalPipeline)native).RequireHandle(command));
                (list as IGpuCommandListNativeRecording)?.AfterNativeRecording();
                list.SetPipeline(managed);
                list.Draw(3);
            }
            device.Submit(list);
            Assert.Equal(new byte[] { 255, 0, 0, 255 }, GpuReadback.ToRgba(device, target, 1, 1));
        }
    }

    static GpuShaderProgram FullscreenRed() => new("native-recording-scissor", "", false,
        new GpuShaderStageCode("triangle", ReadOnlyMemory<byte>.Empty, """
            #include <metal_stdlib>
            using namespace metal;
            vertex float4 triangle(uint id [[vertex_id]]) {
                float2 uv = float2((id << 1) & 2, id & 2);
                return float4(uv * 2.0 - 1.0, 0, 1);
            }
            """, ""),
        new GpuShaderStageCode("shade", ReadOnlyMemory<byte>.Empty, """
            fragment float4 shade() { return float4(1, 0, 0, 1); }
            """, ""), []);
}
