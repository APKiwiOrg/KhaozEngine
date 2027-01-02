using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasDrawsAPictureAndAListThatAreGone() =>
        CanvasDrawsAPictureAndAListThatAreGone(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasDrawsAPictureAndAListThatAreGone() =>
        CanvasDrawsAPictureAndAListThatAreGone(new CppMetalProvider().CreateHeadless().Device);

    static void CanvasDrawsAPictureAndAListThatAreGone(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 8, 4);
        using var canvas = new NativeCanvas(device);
        using var kept = new CanvasRows();
        kept.Box(new Vector4(4, 0, 4, 4), new Vector4(0, 1, 0, 1));
        surface.Record(() =>
        {
            var ended = new CanvasRows();
            using (var picture = surface.Core.CreateTexture([255, 0, 0, 255], 1, 1))
                ended.Picture(new Vector4(0, 0, 4, 4), new Vector4(0, 0, 1, 1), Vector4.One,
                    ended.Tables.Picture(picture.Handle, linear: false));
            canvas.Record(surface.Commands, surface.Framebuffer, ended);
            ended.Dispose();
            canvas.Record(surface.Commands, surface.Framebuffer, kept);
        });

        byte[] rgba = surface.Read();
        for (int x = 0; x < 8; x++)
            Assert.Equal(x < 4 ? (255, 0) : (0, 255), ((int)rgba[x * 4], (int)rgba[x * 4 + 1]));
    }
}
