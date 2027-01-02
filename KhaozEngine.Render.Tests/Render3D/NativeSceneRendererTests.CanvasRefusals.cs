using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void VulkanCanvasNamesTheRowWithAnInvalidTexture(bool foreign)
    {
        var provider = new CppVulkanProvider();
        using var device = provider.CreateHeadless().Device;
        using var other = foreign ? provider.CreateHeadless().Device : null;
        CanvasNamesTheRowWithAnInvalidTexture(device, other);
    }

    [MetalCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetalCanvasNamesTheRowWithAnInvalidTexture(bool foreign)
    {
        var provider = new CppMetalProvider();
        using var device = provider.CreateHeadless().Device;
        using var other = foreign ? provider.CreateHeadless().Device : null;
        CanvasNamesTheRowWithAnInvalidTexture(device, other);
    }

    static void CanvasNamesTheRowWithAnInvalidTexture(IGpuDevice device, IGpuDevice? other)
    {
        var factory = device.Factory;
        using var texture = (other ?? device).Factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 4,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var canvas = new NativeCanvas(device);
        using var rows = new CanvasRows();

        if (other == null)
            texture.Dispose();
        rows.Box(new Vector4(0, 0, 4, 4), new Vector4(0, 0, 1, 1));
        rows.Picture(new Vector4(0, 0, 1, 1), new Vector4(0, 0, 1, 1), Vector4.One,
            rows.Tables.Picture(texture, linear: false));

        using (GpuRecording.Open(device, commands, nameof(CanvasNamesTheRowWithAnInvalidTexture)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 0));
            var error = Assert.Throws<CanvasException>(() => canvas.Record(commands, framebuffer, rows));
            Assert.Equal(khaoz_canvas_reason.KHAOZ_CANVAS_REASON_TEXTURE, error.Reason);
            Assert.Equal(1u, error.Row);

            rows.Clear();
            rows.Box(new Vector4(0, 0, 1, 1), new Vector4(1, 0, 0, 1));
            Assert.Equal(1u, canvas.Record(commands, framebuffer, rows).draws);
        }
        device.Submit(commands);
        byte[] rgba = GpuReadback.ToRgba(device, target, 4, 4);
        Assert.Equal(255, rgba[0]);
        Assert.Equal(0, rgba[2]);
        Assert.Equal(0, rgba[^1]);
    }
}
