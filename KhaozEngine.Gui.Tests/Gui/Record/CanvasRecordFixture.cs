using System;
using System.IO;
using System.Linq;
using System.Reflection;
using KhaozEngine.Imaging;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

internal sealed class CanvasRecordFixture : IDisposable
{
    internal const string ResourceRoot = "KhaozEngine.Tests.Gui.Fixtures.CanvasRecord.";
    internal ThemeFixture Theme { get; } = new();

    internal CanvasRecordFixture()
    {
        CopyTheme("theme.json", ThemeFixture.Main);
        Theme.WriteFile("primary.ttf", DefaultFont.Bytes);
        Theme.WriteFile("alternate.ttf", DefaultFont.Bytes);
        Picture("tile", 12, 8, 1);
        Picture("iron", 18, 18, 2);
        Picture("flare", 12, 4, 3);
        Picture("badge", 12, 8, 4);
    }

    internal const string Detail = "detail";

    /// <summary>Adds the theme in which every number, side and state differs from its neighbours.</summary>
    internal CanvasRecordFixture WithDetail()
    {
        Theme.Offer(Detail);
        CopyTheme("detail.json", Detail);
        Picture("tile", 12, 8, 1, Detail);
        Picture("walk", 10, 12, 5, Detail);
        Picture("stroll", 10, 12, 6, Detail);
        Picture("plate", 21, 15, 7, Detail);
        Picture("post", 7, 16, 8, Detail);
        Picture("beam", 16, 7, 9, Detail);
        Picture("stamp", 11, 9, 10, Detail);
        Picture("stamp.twin", 11, 9, 11, Detail);
        Picture("tight", 9, 7, 12, Detail);
        Picture("tight.twin", 9, 7, 13, Detail);
        Flat("blank", 1, 0, 0, 0, 0);
        Flat("ruby", 1, 255, 0, 0, 255);
        Flat("long", 4096, 90, 160, 210, 170);
        return this;

        void Flat(string name, int width, params byte[] color) =>
            Save(name, PngWriter.Encode([.. Enumerable.Repeat(color, width).SelectMany(pixel => pixel)], width, 1), Detail);
    }

    internal const string Nearer = "nearer";

    /// <summary>Adds a theme in front of the detail theme, which has files of its own with the same names.</summary>
    internal CanvasRecordFixture WithNearer()
    {
        Theme.Offer(Nearer);
        CopyTheme("nearer.json", Nearer);
        Theme.WriteFile("signs.ttf", MappedFont.FarLetter(), Nearer);
        Picture("stamp", 30, 20, 15, Nearer, keep: false);
        return this;
    }

    internal const string Naked = "naked";

    /// <summary>Adds the theme that gives no pad, no smallest size, no gap and no icons.</summary>
    internal CanvasRecordFixture WithNaked()
    {
        Theme.Offer(Naked);
        return WithOneFont("naked.json", Naked);
    }

    internal const string Tiny = "tiny";

    /// <summary>Adds the theme whose pads, gaps and smallest sizes are all half a unit.</summary>
    internal CanvasRecordFixture WithTiny()
    {
        Theme.Offer(Tiny);
        return WithOneFont("tiny.json", Tiny);
    }

    private CanvasRecordFixture WithOneFont(string resource, string theme)
    {
        CopyTheme(resource, theme);
        Theme.WriteFile("only.ttf", DefaultFont.Bytes, theme);
        Picture("dot", 7, 5, 14, theme);
        return this;
    }

    private void CopyTheme(string resource, string theme)
    {
        using Stream stream = Open(resource);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        Theme.WriteFile("theme.json", bytes.ToArray(), theme);
    }

    internal static Stream Open(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceRoot + name)
        ?? throw new FileNotFoundException("Canvas record fixture is missing.", name);

    private void Picture(string name, int width, int height, int seed, string theme = ThemeFixture.Main, bool keep = true)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int at = (y * width + x) * 4;
            rgba[at] = (byte)(30 + (x * 29 + seed * 33) % 220);
            rgba[at + 1] = (byte)(20 + (y * 51 + seed * 49) % 230);
            rgba[at + 2] = (byte)(25 + ((x + y) * 11 + seed * 61) % 210);
            rgba[at + 3] = (byte)((x + 2 * y + seed) % 4 * 85);
        }
        Save(name, PngWriter.Encode(rgba, width, height), theme, keep);
    }

    private void Save(string name, byte[] picture, string theme, bool keep = true)
    {
        Theme.WriteFile(name + ".png", picture, theme);
        if (keep && Environment.GetEnvironmentVariable(RecordGolden.Renew) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), picture);
        }
    }

    public void Dispose() => Theme.Dispose();
}
