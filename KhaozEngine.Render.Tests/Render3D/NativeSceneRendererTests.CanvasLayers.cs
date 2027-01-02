using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeTheory]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    public void VulkanCanvasLayerMatchesInlineDevicePixels(float scale)
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasLayerMatchesInlineDevicePixels(device, scale);
    }

    [MetalCandidateTheory]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    public void MetalCanvasLayerMatchesInlineDevicePixels(float scale)
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasLayerMatchesInlineDevicePixels(device, scale);
    }

    static void CanvasLayerMatchesInlineDevicePixels(IGpuDevice device, float scale)
    {
        const float opacity = 0.996f;
        const float translatedX = -1.75f;
        var transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(translatedX, 0.375f);
        var bounds = new Vector4(0.5f, 1.2f, 7.3f, 5.1f);

        byte[] inline = RenderCanvasLayerContract(device, rows =>
        {
            rows.BeginTransform(transform);
            rows.BeginClip(bounds);
            Lines(rows, opacity);
            rows.EndClip();
            rows.EndTransform();
        });
        byte[] isolated = RenderCanvasLayerContract(device, rows =>
        {
            rows.BeginLayer(bounds, opacity, transform);
            Lines(rows, 1);
            rows.EndLayer();
        });

        Assert.Equal(254, inline[(4 * CanvasWidth + 2) * 4]);
        Assert.Equal(0, inline[(4 * CanvasWidth + 3) * 4]);
        MatchLayerPixels(inline, isolated);
        CompareSnappedLayer(device, scale);

        void Lines(CanvasRows rows, float alpha)
        {
            for (int x = 0; x < 10; x += 2)
                rows.Box(new Vector4((x - translatedX) / scale, 0, 1 / scale, 9), new Vector4(1, 1, 1, alpha));
        }
    }

    static void CompareSnappedLayer(IGpuDevice device, float scale)
    {
        const float opacity = 0.996f;
        var bounds = new Vector4(1, 1, 8, 6);
        var transform = Matrix3x2.CreateScale(scale);
        byte[] inline = RenderCanvasLayerContract(device, rows =>
        {
            rows.BeginTransform(transform);
            rows.BeginClip(bounds);
            Boxes(rows, opacity);
            rows.EndClip();
            rows.EndTransform();
        });
        byte[] isolated = RenderCanvasLayerContract(device, rows =>
        {
            rows.BeginLayer(bounds, opacity, transform);
            Boxes(rows, 1);
            rows.EndLayer();
        });

        Assert.Equal(254, inline[(3 * CanvasWidth + 3) * 4]);
        MatchLayerPixels(inline, isolated);

        static void Boxes(CanvasRows rows, float alpha)
        {
            rows.Box(new Vector4(1, 1, 5, 2), new Vector4(1, 0, 0, alpha), flags: (uint)KHAOZ_CANVAS_SNAP);
            rows.Box(new Vector4(7, 3, 2, 3), new Vector4(0, 1, 0, alpha), flags: (uint)KHAOZ_CANVAS_SNAP);
        }
    }

    [NativeFact]
    public void VulkanCanvasLayerClampsAdditiveColorLikeTheTarget()
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasLayerClampsAdditiveColorLikeTheTarget(device);
    }

    [MetalCandidateFact]
    public void MetalCanvasLayerClampsAdditiveColorLikeTheTarget()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasLayerClampsAdditiveColorLikeTheTarget(device);
    }

    static void CanvasLayerClampsAdditiveColorLikeTheTarget(IGpuDevice device)
    {
        var bounds = new Vector4(1, 1, 4, 4);
        var transform = Matrix3x2.CreateScale(2);

        byte[] inline = RenderCanvasLayerContract(device, rows =>
        {
            rows.BeginTransform(transform);
            Paint(rows);
            rows.EndTransform();
        });
        byte[] isolated = RenderCanvasLayerContract(device, rows =>
        {
            rows.BeginLayer(bounds, 1, transform);
            Paint(rows);
            rows.EndLayer();
        });

        Assert.InRange(inline[(3 * CanvasWidth + 3) * 4], 127, 128);
        MatchLayerPixels(inline, isolated);

        void Paint(CanvasRows rows)
        {
            for (int i = 0; i < 3; i++)
                rows.Box(bounds, new Vector4(1, 0, 0, 1), flags: (uint)KHAOZ_CANVAS_ADDITIVE);
            rows.Box(bounds, new Vector4(0, 0, 0, 0.5f));
        }
    }

    static byte[] RenderCanvasLayerContract(IGpuDevice device, Action<CanvasRows> build)
    {
        var factory = device.Factory;
        using var canvas = new NativeCanvas(device);
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(CanvasWidth, CanvasHeight,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var rows = new CanvasRows();
        build(rows);

        using (GpuRecording.Open(device, commands, nameof(RenderCanvasLayerContract)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 0));
            canvas.Record(commands, framebuffer, rows);
        }

        device.Submit(commands);
        return GpuReadback.ToRgba(device, target, CanvasWidth, CanvasHeight);
    }

    static void MatchLayerPixels(byte[] inline, byte[] isolated)
    {
        Assert.Equal(inline.Length, isolated.Length);
        for (int i = 0; i < inline.Length; i++)
            Assert.True(Math.Abs(inline[i] - isolated[i]) <= 2,
                $"Layer pixel ({i / 4 % CanvasWidth}, {i / 4 / CanvasWidth}) channel {i % 4}, inline {inline[i]}, isolated {isolated[i]}.");
    }

    [NativeFact]
    public void VulkanCanvasLayerPoolReusesAndReleasesResizedTargets()
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasLayerPoolReusesAndReleasesResizedTargets(device);
    }

    [MetalCandidateFact]
    public void MetalCanvasLayerPoolReusesAndReleasesResizedTargets()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasLayerPoolReusesAndReleasesResizedTargets(device);
    }

    static void CanvasLayerPoolReusesAndReleasesResizedTargets(IGpuDevice device)
    {
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(744, 548,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var canvas = new NativeCanvas(device);
        using var rows = new CanvasRows();
        ulong previous = 0;
        int changes = 0;

        for (int frame = 0; frame <= 120; frame++)
        {
            rows.Clear();
            var bounds = new Vector4(0, 0, 600 + frame, 400 + frame);
            rows.BeginLayer(bounds, 0.5f);
            rows.Box(bounds, Vector4.One);
            rows.EndLayer();
            ulong bytes = Record();
            if (bytes != previous)
                changes++;
            previous = bytes;
        }

        ulong oneTarget = 720UL * 520 * 4;
        Assert.InRange(previous, oneTarget, oneTarget * 3 / 2);
        Assert.InRange(changes, 2, 12);
        rows.Clear();
        for (int frame = 0; frame < 30; frame++)
            previous = Record();
        Assert.Equal(0UL, previous);

        using var layerRows = new CanvasRows();
        var panel = new Vector4(0, 0, 64, 64);
        layerRows.BeginLayer(panel, 0.5f);
        layerRows.Box(panel, Vector4.One);
        layerRows.EndLayer();
        rows.Box(new Vector4(70, 0, 2, 2), Vector4.One);
        ulong original = 0;
        for (int frame = 0; frame < 60; frame++)
        {
            using (GpuRecording.Open(device, commands, nameof(CanvasLayerPoolReusesAndReleasesResizedTargets)))
            {
                ulong held = canvas.Record(commands, framebuffer, layerRows).layer_pool_bytes;
                if (frame == 0)
                {
                    Assert.True(held > 0);
                    original = held;
                }
                Assert.Equal(original, held);
                for (int call = 1; call < 12; call++)
                    Assert.Equal(original, canvas.Record(commands, framebuffer, rows).layer_pool_bytes);
            }
            device.Submit(commands);
            device.WaitForIdle();
        }

        ulong Record()
        {
            ulong bytes;
            using (GpuRecording.Open(device, commands, nameof(CanvasLayerPoolReusesAndReleasesResizedTargets)))
                bytes = canvas.Record(commands, framebuffer, rows).layer_pool_bytes;
            device.Submit(commands);
            device.WaitForIdle();
            return bytes;
        }
    }
}
