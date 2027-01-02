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
using KhaozEngine.Native.Interop;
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

    [NativeFact]
    public void VulkanCanvasRepeatsARefusedUpload() =>
        CanvasRepeatsARefusedUpload(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasRepeatsARefusedUpload() =>
        CanvasRepeatsARefusedUpload(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasKeepsEverythingUnderAnUnevenZoom() =>
        CanvasKeepsEverythingUnderAnUnevenZoom(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasKeepsEverythingUnderAnUnevenZoom() =>
        CanvasKeepsEverythingUnderAnUnevenZoom(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasRepeatsARefusedUpload(IGpuDevice device)
    {
        using var owned = device;
        var recorder = new SceneGpuCreationRecorder(device);
        using var surface = new CanvasBatchSurface(recorder);
        var batch = surface.Batch;
        foreach (bool end in new[] { false, true })
        {
            Action submit = end ? batch.End : batch.Flush;
            surface.Record(() =>
            {
                batch.Begin();
                batch.Draw(surface.White, new Rect(1, 1, 8, 8), Color.White);
                batch.OpenCanvas(out _)!.Box(new Vector4(20, 1, 8, 8), Vector4.One);
                recorder.RefuseBufferWrite = new IOException();
                Assert.Throws<IOException>(submit);
                submit();
                if (!end) batch.End();
            });
            byte[] pixels = surface.Read();
            AssertCanvasRgb(surface, pixels, 4, 4, 255, 255, 255);
            AssertCanvasRgb(surface, pixels, 23, 4, 255, 255, 255);
        }

        surface.Record(() =>
        {
            batch.Begin();
            batch.OpenCanvas(out _)!.Box(new Vector4(1, 1, -3, 5), Vector4.One);
            batch.Draw(surface.White, new Rect(1, 1, 8, 8), Color.White);
            Assert.Throws<CanvasException>(batch.End);
            batch.End();
        });
        AssertCanvasRgb(surface, surface.Read(), 4, 4, 0, 0, 0);
    }

    private static void CanvasKeepsEverythingUnderAnUnevenZoom(IGpuDevice device)
    {
        using var owned = device;
        using var font = new NativeFont(DefaultFont.Bytes);
        const int far = 1200;
        // At one scale for both axes, or at the full size of a small turned text, the layer would not hold the far end.
        // The target shows the bar of the first letter, the stems of the second and the whole third one.
        Check(new(4, 0, 0, 0.25f, 0, 0), 64, far, text: 130, new(-120, 1050));
        Check(new(0.25f, 0, 0, 4, 0, 0), far, 64, text: 130, new(1050, -200));
        Check(new(0, 0.05f, -0.05f, 0, 64, 0), 64, far, text: 400, new(50, 1050));

        void Check(Matrix3x2 zoom, int width, int height, float text, Vector2 letter)
        {
            using var surface = new CanvasBatchSurface(device, width, height);
            var batch = surface.Batch;
            Assert.True(Matrix3x2.Invert(zoom, out Matrix3x2 inverse));
            bool wide = width > height;
            surface.Record(() =>
            {
                batch.Begin(new Matrix4x4(zoom), SamplerMode.Point);
                CanvasRows rows = batch.OpenCanvas(out _)!;
                rows.Box(Enclosing(wide ? new(1150, 20, 30, 20) : new(20, 1150, 20, 30)), new Vector4(0, 1, 0, 1));
                rows.Text(font, "H", Vector2.Transform(letter, inverse), new khaoz_text_style { size = text },
                    new Vector4(1, 0, 0, 1));
                batch.End();
            });
            byte[] pixels = surface.Read();
            AssertCanvasRgb(surface, pixels, wide ? 1165 : 30, wide ? 30 : 1165, 0, 255, 0);
            bool ink = false;
            for (int index = 0; index < pixels.Length; index += 4) ink |= pixels[index] > 128;
            Assert.True(ink);

            Vector4 Enclosing(Vector4 pixel)
            {
                Vector2 a = Vector2.Transform(new(pixel.X, pixel.Y), inverse);
                Vector2 b = Vector2.Transform(new(pixel.X + pixel.Z, pixel.Y + pixel.W), inverse);
                Vector2 start = Vector2.Min(a, b), size = Vector2.Abs(b - a);
                return new(start, size.X, size.Y);
            }
        }
    }

    private static void CanvasKeepsClipBoundariesAndRecoversFromRefusal(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        using var font = surface.Core.LoadDefaultFont(12);
        using var folder = new ThemeCanvasFolder();
        folder.Write(""" "styles":{"box":{"radius":0,"rest":{"fill":"#00ff00","border":"none"}},"button":{}} """);
        using var theme = new WindowTheme(surface.Batch, folder.Library, "neutral");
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
        using var theme = new WindowTheme(surface.Batch, folder.Library, "neutral");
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
        using var rows = new CanvasRows();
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
