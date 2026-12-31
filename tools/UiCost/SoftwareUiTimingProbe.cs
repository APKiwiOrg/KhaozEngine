using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Tests.Render3D;

public sealed class SoftwareUiTimingProbe(Action<string> write)
{
    private readonly record struct Tile(Vector4 Bounds, string Style, bool Panel, bool Icon, string? Text, bool SoftText);

    public void ReportSoftwareUiRatio(int width, bool grid)
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        string adapter = device.Capabilities.DeviceName;
        if (!adapter.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected software Vulkan, got {adapter}.");

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("engine-ui-timing-");
        try
        {
            Paint(device, fixture.FullName, width, grid, adapter);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private void Paint(IGpuDevice device, string root, int width, bool grid, string adapter)
    {
        int height = width * 9 / 16;
        float factor = width / 1920f;
        using var old = new CanvasBatchSurface(device, width, height);
        using var current = new CanvasBatchSurface(device, width, height);
        using var oldFont = old.Core.LoadDefaultFont(15 * factor);
        using var icon = old.Core.CreateTexture([230, 150, 120, 210], 1, 1);
        using var canvas = new NativeCanvas(device);
        using var assets = BuildAssets(device, root, factor);
        var tiles = Layout(grid);
        var oldWidgets = tiles.Select(tile =>
        {
            var pixels = tile.Bounds * factor;
            var rect = new Rect(pixels.X, pixels.Y, pixels.Z, pixels.W);
            LocalizedText label = tile.Text is { } words ? (LocalizedText)new StringId(words) : default;
            return (Tile: tile, Rect: rect, Panel: new Panel(rect), Button: new Button(rect, label, oldFont));
        }).ToArray();

        var rows = new CanvasRows();
        var boxes = new ThemeDrawing(rows);
        var lettering = new ThemeTextDrawing(rows);
        boxes.BeginFrame(assets, 0, steady: true);
        bool opened = false;
        foreach (Tile tile in tiles)
        {
            if (tile.Panel)
            {
                if (opened) boxes.EndWindow();
                boxes.BeginWindow(tile.Bounds);
                opened = true;
            }
            var box = boxes.BeginBox(tile.Bounds, assets.Styles.Style(tile.Style), StyleState.Rest, window: tile.Panel);
            if (tile.Icon)
                boxes.Content(box, icon.Handle, new Vector4(tile.Bounds.X + 8, tile.Bounds.Y + 8, 26, 26),
                    new(0, 0, 1, 1), linear: true);
            if (tile.Text is { } words)
                lettering.Text(assets, box, assets.Styles.Text(tile.SoftText ? "sample.soft" : "text.label"),
                    words, tile.Bounds, new ThemeTextLayout(), ThemeTextAnchor.Centre);
            boxes.EndBox(box);
        }
        if (opened) boxes.EndWindow();

        void Today()
        {
            old.Batch.Begin();
            foreach (var widget in oldWidgets)
            {
                if (widget.Tile.Style == "scrim")
                    old.Batch.Draw(old.White, widget.Rect, Color.FromBytes(0, 0, 0, 102));
                else if (widget.Tile.Panel)
                    widget.Panel.Draw(old.Batch, old.White);
                else
                    widget.Button.Draw(old.Batch, old.White);
                if (widget.Tile.Icon)
                    old.Batch.Draw(icon, new Rect(widget.Rect.X + 8 * factor, widget.Rect.Y + 8 * factor,
                        26 * factor, 26 * factor), Color.White);
            }
            old.Batch.End();
        }

        void New()
        {
            QuadPictures.Exact(false);
            QuadPictures.Options(true, true);
            canvas.Record(current.Commands, current.Framebuffer, rows);
        }
        void Before()
        {
            QuadPictures.Exact(true, legacy: true);
            canvas.Record(current.Commands, current.Framebuffer, rows);
        }
        void RoundOne()
        {
            QuadPictures.RoundOne();
            QuadPictures.Options(false, false);
            canvas.Record(current.Commands, current.Framebuffer, rows);
        }
        var beforeRatios = new List<double>();
        var roundOneRatios = new List<double>();

        using var timestamps = device.Factory.CreateTimestampPool(2);
        ulong[] ticks = new ulong[2];
        var ratios = new List<double>();
        double Sample(CanvasBatchSurface target, Action draw, IGpuFramebuffer boundary)
        {
            using (GpuRecording.Open(device, target.Commands, "Software UI timing"))
            {
                target.Commands.BeginTimestamps(timestamps, 2);
                target.Commands.WriteTimestamp(timestamps, 0);
                for (int pass = 0; pass < 4; pass++)
                {
                    target.BeginFrame();
                    draw();
                    target.Commands.SetFramebuffer(boundary);
                }
                ((IGpuCommandListTimestampEnd)target.Commands).FinishTimestampsOnEnd(timestamps, 1);
            }
            using var fence = device.Factory.CreateFence();
            device.Submit(target.Commands, fence);
            device.WaitForIdle();
            if (timestamps.TryResolve(fence, ticks, out double period) != GpuTimestampStatus.Ready)
                throw new InvalidOperationException("Software Vulkan timestamps were unavailable.");
            return (ticks[1] - ticks[0]) * period;
        }

        for (int round = -3; round < 17; round++)
        {
            bool reversed = (round & 1) != 0;
            double first = reversed ? Sample(current, New, old.Framebuffer) : Sample(old, Today, current.Framebuffer);
            double before = Sample(current, Before, old.Framebuffer);
            double roundOne = Sample(current, RoundOne, old.Framebuffer);
            double empty = Sample(old, static () => { }, current.Framebuffer);
            double last = reversed ? Sample(old, Today, current.Framebuffer) : Sample(current, New, old.Framebuffer);
            double today = reversed ? last : first;
            double themed = reversed ? first : last;
            if (round >= 0 && today > empty && themed > empty)
                ratios.Add((themed - empty) / (today - empty));
            if (round >= 0 && today > empty && before > empty)
                beforeRatios.Add((before - empty) / (today - empty));
            if (round >= 0 && today > empty && roundOne > empty)
                roundOneRatios.Add((roundOne - empty) / (today - empty));
        }

        ratios.Sort();
        string name = grid ? "grid" : "controls";
        string result = ratios.Count == 0 ? "below timing floor" :
            string.Create(CultureInfo.InvariantCulture, $"{ratios[0]:F2}x / {ratios[ratios.Count / 2]:F2}x");
        string line = $"{adapter} | {name} {width}x{height} | new / today min / median {result} | {ratios.Count}/17 valid";
        write(line);
        beforeRatios.Sort();
        string baseline = beforeRatios.Count == 0 ? "below timing floor" :
            string.Create(CultureInfo.InvariantCulture, $"{beforeRatios[0]:F2}x / {beforeRatios[beforeRatios.Count / 2]:F2}x");
        write($"{adapter} | {name} {width}x{height} | before / today min / median {baseline} | {beforeRatios.Count}/17 valid");
        roundOneRatios.Sort();
        string roundOneRatio = roundOneRatios.Count == 0 ? "below timing floor" :
            string.Create(CultureInfo.InvariantCulture, $"{roundOneRatios[0]:F2}x / {roundOneRatios[roundOneRatios.Count / 2]:F2}x");
        write($"{adapter} | {name} {width}x{height} | round one / today min / median {roundOneRatio} | {roundOneRatios.Count}/17 valid");
        QuadPictures.Exact(false);
    }

    private static List<Tile> Layout(bool grid)
    {
        var tiles = new List<Tile>();
        if (grid)
        {
            for (int pane = 0; pane < 2; pane++)
            {
                float x = 410 + pane * 570;
                tiles.Add(new(new(x, 145, 530, 650), pane == 0 ? "sample.panel.shadow" : "sample.panel", true, false, null, false));
                for (int i = 0; i < 65; i++)
                {
                    string style = i % 4 == 1 ? "sample.frame" : i < 54 ? "sample.picture" : "sample.cell";
                    tiles.Add(new(new(x + 20 + i % 8 * 61, 210 + i / 8 * 59, 55, 53), style, false,
                        i % 3 != 2 && i < 57, i % 2 == 1 ? "12" : null, i % 4 == 3));
                }
            }
        }
        else
        {
            tiles.Add(new(new(0, 0, 1920, 1080), "scrim", false, false, null, false));
            tiles.Add(new(new(510, 170, 900, 700), "sample.panel", true, false, null, false));
            for (int i = 0; i < 28; i++)
            {
                string style = i < 15 ? "sample.frame" : i < 22 ? "sample.picture" : "sample.cell";
                tiles.Add(new(new(560 + i % 2 * 420, 245 + i / 2 * 40, 365, 32), style, false, false, "Sample value", false));
            }
        }
        return tiles;
    }

    private static ThemeAssets BuildAssets(IGpuDevice device, string folder, float factor)
    {
        const int extent = 32;
        var pixels = new byte[extent * extent * 4];
        for (int y = 0; y < extent; y++)
        for (int x = 0; x < extent; x++)
        {
            int distance = Math.Min(Math.Min(x, y), Math.Min(extent - 1 - x, extent - 1 - y));
            int i = (y * extent + x) * 4;
            pixels[i] = 170;
            pixels[i + 1] = 140;
            pixels[i + 2] = 95;
            pixels[i + 3] = (byte)(distance < 6 ? 80 : 0);
        }
        File.WriteAllBytes(Path.Combine(folder, "edge.png"), PngWriter.Encode(pixels, extent, extent));
        File.WriteAllText(Path.Combine(folder, "theme.json"), """
            {
              "format": 1,
              "extends": "plain",
              "pictures": {"edge":{"file":"edge.png","parts":9,"cut":[4,4,4,4]},"tile":{"file":"edge.png"}},
              "texts": {"sample.soft":{"parent":"text.label","shadow":{"offset":[1,2],"soft":2,"color":"#08090ab0"}}},
              "styles": {
                "sample.panel":{"parent":"window","rest":{"picture":"edge","light":{"name":"edge","opacity":0.4}}},
                "sample.panel.shadow":{"parent":"sample.panel","rest":{"shadow":{"offset":[0,4],"soft":10,"color":"#00000090"}}},
                "sample.cell":{"parent":"button","rest":{"fill":"#3f474f","border":"none"}},
                "sample.frame":{"parent":"sample.cell","rest":{"picture":"edge"}},
                "sample.picture":{"parent":"sample.cell","rest":{"picture":"tile","cover":{"name":"tile","opacity":0.3}}}
              }
            }
            """);
        var library = new ThemeLibrary();
        library.Register("fixture", folder);
        var stamps = new List<ThemeFileStamp>();
        ThemeDocument document = ThemeStack.Read(library, "fixture", stamps);
        Theme theme = ThemeReader.Build(document, "fixture", false, stamps);
        using var fonts = ThemeFonts.Read(theme, stamps, null);
        var sources = Enumerable.Repeat(new ImageRgba(pixels, extent, extent), theme.Pictures.Length).ToArray();
        using var prepared = PreparedTheme.Rescale(theme, factor, [.. stamps], fonts, sources);
        return new ThemeAssets(device, prepared);
    }
}
