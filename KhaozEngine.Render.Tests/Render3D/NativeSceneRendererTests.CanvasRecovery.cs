using System;
using System.IO;
using System.Numerics;
using System.Threading;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_reason;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasKeepsClipBoundariesAndRecoversFromRefusal() =>
        CanvasKeepsClipBoundariesAndRecoversFromRefusal(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasKeepsClipBoundariesAndRecoversFromRefusal() =>
        CanvasKeepsClipBoundariesAndRecoversFromRefusal(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasDisposalCanBeRetriedOnTheRecordingThread() =>
        CanvasDisposalCanBeRetriedOnTheRecordingThread(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasDisposalCanBeRetriedOnTheRecordingThread() =>
        CanvasDisposalCanBeRetriedOnTheRecordingThread(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasDrawsZoomedThemeTextBesideSprites() =>
        CanvasDrawsZoomedThemeTextBesideSprites(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasDrawsZoomedThemeTextBesideSprites() =>
        CanvasDrawsZoomedThemeTextBesideSprites(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasKeepsClipBoundariesAndRecoversFromRefusal(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        using var font = surface.Core.LoadDefaultFont(12);
        using var folder = new ThemeCanvasFolder();
        folder.Write(""" "styles":{"box":{"radius":0,"rest":{"fill":"#00ff00","border":"none"}},"button":{}} """);
        using var theme = new ThemeWindow(surface.Batch, folder.Library, "neutral");
        var batch = surface.Batch;
        var invisible = new Button(new Rect(5, 5, 10, 10), default, font) { Opacity = 0 };
        var outside = new Panel(new Rect(31, 7, 10, 10));
        var panel = new Panel(new Rect(0, 0, 45, 30));
        Rect clip = new(0, 0, 20, 20);
        theme.BeginFrame(surface.Width, surface.Height, 1, 0, steady: true);

        CheckEmptyWidget(invisible.Draw, push: true);
        CheckEmptyWidget(invisible.Draw, push: false);
        CheckEmptyWidget(outside.Draw, push: false);

        surface.Record(() =>
        {
            batch.Begin();
            batch.SetScissor(clip);
            batch.OpenCanvas(out _)!.Box(new Vector4(1, 1, -3, 5), Vector4.One);
            Assert.Equal(KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, Assert.Throws<CanvasException>(batch.End).Reason);
            Assert.Throws<InvalidOperationException>(batch.Flush);
            batch.Begin();
            Assert.True(batch.HasCanvas);
            panel.Draw(batch, surface.White);
            batch.Draw(surface.White, new Rect(8, 8, 30, 20), Color.White);
            batch.End();
        });
        byte[] pixels = surface.Read();
        AssertCanvasRgb(surface, pixels, 3, 3, 0, 255, 0);
        AssertCanvasRgb(surface, pixels, 10, 10, 255, 255, 255);
        AssertCanvasRgb(surface, pixels, 35, 12, 0, 0, 0);

        void CheckEmptyWidget(Action<SpriteBatch, Texture2D> draw, bool push)
        {
            surface.Record(() =>
            {
                batch.Begin();
                if (!push) batch.SetScissor(clip);
                draw(batch, surface.White);
                if (push) batch.SetScissor(clip);
                else batch.ClearScissor();
                panel.Draw(batch, surface.White);
                batch.End();
            });
            byte[] pixels = surface.Read();
            AssertCanvasRgb(surface, pixels, 10, 10, 0, 255, 0);
            AssertCanvasRgb(surface, pixels, 35, 24, 0, push ? 0 : 255, 0);
        }
    }

    private static void CanvasDrawsZoomedThemeTextBesideSprites(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 480, 480);
        using var folder = new ThemeCanvasFolder();
        File.WriteAllText(folder.File("theme.json"), """
            {
                "format":1,
                "extends":"plain",
                "texts":{
                    "large":{"font":"plain","size":16,"line":1,"color":"#ff0000"},
                    "edged":{"font":"plain","size":16,"line":1,"color":"#ff0000","outline":{"width":8,"color":"#00ff00"}}
                },
                "styles":{"native.large":{"text":"large","ink":"#ff0000"},"native.edged":{"text":"edged","ink":"#ff0000"}}
            }
            """);
        using var font = surface.Core.LoadDefaultFont(12);
        using var theme = new ThemeWindow(surface.Batch, folder.Library, "neutral");
        var batch = surface.Batch;
        theme.BeginFrame(surface.Width, surface.Height, 1, 0, steady: true);

        Draw("native.large", 18, 2);
        Draw("native.edged", 1, 5);

        void Draw(string style, float labelScale, float zoom)
        {
            var label = new Label(new Rect(0, 0, 400, 400), new StringId("H"), font)
            {
                StyleName = style,
                Scale = labelScale,
                VerticalCenter = false,
            };
            surface.Record(() =>
            {
                batch.Begin(Matrix4x4.CreateScale(zoom, zoom, 1), SamplerMode.Point);
                label.Draw(batch);
                batch.Draw(surface.White, new Rect(0, 0, 6, 6), new Color(0, 0, 1));
                batch.End();
            });
            byte[] pixels = surface.Read();
            AssertCanvasRgb(surface, pixels, 4, 4, 0, 0, 255);
            bool visible = false;
            for (int index = 0; index < pixels.Length; index += 4)
                visible |= pixels[index] > 128;
            Assert.True(visible);
        }
    }

    private static void CanvasDisposalCanBeRetriedOnTheRecordingThread(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        var batch = surface.Batch;
        using var lease = NativeCanvasLease.Borrow(device, surface.Framebuffer.Outputs);
        NativeCanvas original = lease.Canvas;
        surface.Record(() =>
        {
            batch.Begin();
            batch.OpenCanvas(out _)!.Box(new Vector4(1, 1, 4, 4), Vector4.One);
            batch.End();
        });
        Assert.Equal(KHAOZ_CANVAS_REASON_THREAD,
            Assert.IsType<CanvasException>(OnOtherThread(lease.Dispose)).Reason);
        Assert.Same(original, lease.Canvas);
        lease.Dispose();

        var error = Assert.IsType<GpuDiagnosticFailureException>(OnOtherThread(batch.Dispose));
        Assert.Equal(KHAOZ_CANVAS_REASON_THREAD,
            Assert.IsType<CanvasException>(Assert.Single(error.Failures).Error).Reason);

        using (var retry = NativeCanvasLease.Borrow(device, surface.Framebuffer.Outputs))
            Assert.Same(original, retry.Canvas);
        batch.Dispose();
        var rows = new CanvasRows();
        Assert.Throws<ObjectDisposedException>(() => original.Record(surface.Commands, surface.Framebuffer, rows));

        static Exception? OnOtherThread(Action dispose)
        {
            Exception? failure = null;
            var thread = new Thread(() => failure = Record.Exception(dispose));
            thread.Start();
            thread.Join();
            return failure;
        }
    }
}
