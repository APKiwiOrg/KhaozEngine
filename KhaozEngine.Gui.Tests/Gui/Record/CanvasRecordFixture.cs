using System;
using System.IO;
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
        using (Stream stream = Open("theme.json"))
        using (var bytes = new MemoryStream())
        {
            stream.CopyTo(bytes);
            Theme.WriteFile("theme.json", bytes.ToArray());
        }
        Theme.WriteFile("primary.ttf", DefaultFont.Bytes);
        Theme.WriteFile("alternate.ttf", DefaultFont.Bytes);
        Picture("tile", 12, 8, 1);
        Picture("iron", 18, 18, 2);
        Picture("flare", 12, 4, 3);
        Picture("badge", 12, 8, 4);
    }

    internal static Stream Open(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceRoot + name)
        ?? throw new FileNotFoundException("Canvas record fixture is missing.", name);

    private void Picture(string name, int width, int height, int seed)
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
        byte[] picture = PngWriter.Encode(rgba, width, height);
        Theme.WriteFile(name + ".png", picture);
        if (Environment.GetEnvironmentVariable(RecordGolden.Renew) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), picture);
        }
    }

    public void Dispose() => Theme.Dispose();
}
