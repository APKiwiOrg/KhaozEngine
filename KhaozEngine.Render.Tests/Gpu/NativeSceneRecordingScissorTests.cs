using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeSceneRecordingScissorTests
{
    [NativeRendererCandidateTheory]
    [InlineData(16)]
    public void ManagedScissorAfterNativeSceneUsesTheReboundTarget(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        var factory = device.Factory;
        using var texture = factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)extent, (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, framebuffer.Outputs, renderer: RendererKind.Native);
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = Color.Black;
        scene.Post.RenderScale = RenderScale.MatchViewport;

        var bundle = GpuShaderBundle.FromAssembly(typeof(NativeSceneRecordingScissorTests).Assembly);
        using var red = factory.CreateShaders(bundle.Get("landing12Metal.resolve-red"));
        using var green = factory.CreateShaders(bundle.Get("landing12Metal.pipeline-fullscreen"));
        using var redPipeline = ScissoredPipeline(factory, framebuffer.Outputs, red);
        using var greenPipeline = ScissoredPipeline(factory, framebuffer.Outputs, green);
        using var commands = factory.CreateCommandList();
        scene.Begin();
        scene.PrepareFrame(extent, extent);

        const int clipX = 9, clipY = 7, clipWidth = 4, clipHeight = 5;
        using (GpuRecording.Open(device, commands, nameof(ManagedScissorAfterNativeSceneUsesTheReboundTarget)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.SetScissorRect(0, 0, 0, 5, 7);
            scene.RenderInternal(commands, extent, extent, framebuffer);

            commands.SetFramebuffer(framebuffer);
            commands.SetPipeline(redPipeline);
            commands.Draw(3);
            commands.SetPipeline(greenPipeline);
            commands.SetScissorRect(0, clipX, clipY, clipWidth, clipHeight);
            commands.Draw(3);
        }
        device.Submit(commands);

        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
        byte[] expected = new byte[extent * extent * 4];
        for (int y = 0; y < extent; y++)
        for (int x = 0; x < extent; x++)
        {
            int pixel = (y * extent + x) * 4;
            bool inside = x >= clipX && x < clipX + clipWidth && y >= clipY && y < clipY + clipHeight;
            expected[pixel] = inside ? (byte)0 : byte.MaxValue;
            expected[pixel + 1] = inside ? byte.MaxValue : (byte)0;
            expected[pixel + 3] = byte.MaxValue;
        }
        Assert.Equal(expected, GpuReadback.ToRgba(device, texture, extent, extent));
    }

    static IGpuPipeline ScissoredPipeline(IGpuResourceFactory factory, GpuOutputDescription output, IGpuShaderSet shaders) =>
        factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: false, scissorTestEnabled: true),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = output,
        });
}
