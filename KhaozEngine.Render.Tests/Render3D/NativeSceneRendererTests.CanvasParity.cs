using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeTheory]
    [InlineData("box")]
    [InlineData("picture")]
    [InlineData("tinted")]
    [InlineData("rounded")]
    [InlineData("clip")]
    [InlineData("additive")]
    public void VulkanCanvasMatchesTheSpriteBatchContract(string item)
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasParity.Holds(device, item);
    }

    [MetalCandidateTheory]
    [InlineData("box")]
    [InlineData("picture")]
    [InlineData("tinted")]
    [InlineData("rounded")]
    [InlineData("clip")]
    [InlineData("additive")]
    public void MetalCanvasMatchesTheSpriteBatchContract(string item)
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasParity.Holds(device, item);
    }

    [NativeFact]
    public void VulkanCanvasReusesManagedStorageAtWarmCounts()
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasReusesManagedStorageAtWarmCounts(device);
    }

    [MetalCandidateFact]
    public void MetalCanvasReusesManagedStorageAtWarmCounts()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasReusesManagedStorageAtWarmCounts(device);
    }

    static void CanvasReusesManagedStorageAtWarmCounts(IGpuDevice device)
    {
        const int maximum = 600;
        var factory = device.Factory;
        using var rows = new CanvasRows();
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(40, 40,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var canvas = new NativeCanvas(device);
        using var font = new NativeFont(DefaultFont.Bytes);

        using (GpuRecording.Open(device, commands, nameof(CanvasReusesManagedStorageAtWarmCounts)))
        {
            PrepareRows(maximum);
            canvas.Record(commands, framebuffer, rows);
            PrepareRows(maximum);
            canvas.Record(commands, framebuffer, rows);

            long before = GC.GetAllocatedBytesForCurrentThread();
            PrepareRows(maximum / 2);
            uint smaller = canvas.Record(commands, framebuffer, rows).draws;
            PrepareRows(maximum);
            uint larger = canvas.Record(commands, framebuffer, rows).draws;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(1u, smaller);
            Assert.Equal(1u, larger);
            Assert.Equal(0L, allocated);
        }
        device.Submit(commands);
        device.WaitForIdle();

        void PrepareRows(int count)
        {
            rows.Clear();
            rows.BeginClip(new Vector4(0, 0, 40, 40), new Vector4(2));
            for (int i = 0; i < count; i++)
                rows.Box(new Vector4(i % 20, i / 20, 1, 1), Vector4.One);
            Span<char> number = stackalloc char[8];
            count.TryFormat(number, out int digits);
            rows.Text(font, number[..digits], Vector2.Zero, new khaoz_text_style { size = 14 }, Vector4.One,
                new CanvasTextOutline(1, Vector4.UnitW), new CanvasTextShadow(Vector2.One, 3, Vector4.UnitW));
            rows.BeginLayer(new Vector4(0, 0, 40, 40), 1, Matrix3x2.CreateTranslation(0.5f, 0), atRest: true);
            rows.Box(new Vector4(1, 1, 5, 5), Vector4.One);
            rows.EndLayer();
            rows.EndClip();
        }
    }
}
