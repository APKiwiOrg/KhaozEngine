using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>Theme folders of one test, below a temporary folder that goes away with it.</summary>
internal sealed class ThemeFixture : IDisposable
{
    internal const string Main = "main";

    private static readonly string NeutralJson = ReadNeutral();
    private readonly List<string> _offered = [];
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khaoz-theme-");

    internal ThemeFixture() => Offer(Main);

    internal ThemeLibrary Library { get; } = new();

    internal string Root => _root.FullName;

    /// <summary>The neutral example with all files that it names.</summary>
    internal static ThemeFixture Neutral()
    {
        var fixture = new ThemeFixture();
        fixture.WriteNeutralFiles();
        fixture.WriteTheme(NeutralNode());
        return fixture;
    }

    internal static JsonObject NeutralNode() => JsonNode.Parse(NeutralJson)!.AsObject();

    /// <summary>The smallest theme that is complete: the two roots and one font.</summary>
    internal static JsonObject SmallNode() => JsonNode.Parse("""
        {
          "format": 1,
          "fonts": { "plain": { "file": "plain.ttf" } },
          "texts": { "text": { "font": "plain", "size": 16, "line": 1.25, "color": "#ffffff" } },
          "styles": { "box": {} }
        }
        """)!.AsObject();

    internal void WriteNeutralFiles()
    {
        foreach (string font in (string[])["plain-500", "plain-700", "icons"]) WriteFile($"fonts/{font}.ttf", "font"u8);
        WritePicture("pictures/stripe.png", 64, 32);
        WritePicture("pictures/corner.png", 48, 48);
        WritePicture("pictures/glow.png", 256, 192);
    }

    /// <summary>Writes a small theme and its font, after a change.</summary>
    internal void WriteSmall(string theme, Action<JsonObject> change)
    {
        JsonObject json = SmallNode();
        change(json);
        WriteFile("plain.ttf", "font"u8, theme);
        WriteTheme(json, theme);
    }

    /// <summary>Reads the small theme with a change straight from memory, which spares a file for each of many themes.</summary>
    internal Theme ReadSmall(Action<JsonObject> change, bool findHiddenStates = false)
    {
        JsonObject json = SmallNode();
        change(json);
        return ThemeReader.Build(ThemeDocumentReader.Read(Encoding.UTF8.GetBytes(json.ToJsonString()), new ThemeFolder(Main, Folder())), Main, findHiddenStates);
    }

    internal void WriteRenderableFont(string theme = Main) =>
        WriteFile("plain.ttf", KhaozEngine.Render2D.DefaultFont.Bytes, theme);

    internal string Folder(string theme = Main) => Path.Combine(Root, theme);

    internal void Offer(string theme)
    {
        Directory.CreateDirectory(Folder(theme));
        Library.Register(theme, Folder(theme));
        _offered.Add(theme);
    }

    internal void WriteTheme(JsonNode json, string theme = Main) => WriteFile("theme.json", Encoding.UTF8.GetBytes(json.ToJsonString()), theme);

    internal void WriteFile(string path, ReadOnlySpan<byte> bytes, string theme = Main)
    {
        string full = Path.Combine(Folder(theme), path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    internal void WritePicture(string path, int width, int height, string theme = Main) => WriteFile(path, PngStart(width, height), theme);

    /// <summary>The first bytes of a PNG with four channels, all that the reader looks at.</summary>
    internal static byte[] PngStart(int width, int height)
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 0, 0, 0, 0, 0, 8, 6, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    internal Theme Read(string theme = Main, bool findHiddenStates = false)
    {
        ReaderInputCapture.Collect(Root, _offered, theme, findHiddenStates);
        return ThemeReader.Read(Library, theme, findHiddenStates);
    }

    internal PreparedTheme Prepare(float factor = 1, bool keepImages = false) =>
        PreparedTheme.Read(Library, Main, factor, notices: false, [], null, keepImages);

    /// <summary>Puts a value at a way of keys, or takes the key away for null.</summary>
    internal static void Set(JsonObject json, string way, string? value)
    {
        string[] keys = way.Split('/');
        JsonObject at = json;
        foreach (string key in keys[..^1])
        {
            if (at[key] is not JsonObject next) at[key] = next = [];
            at = next;
        }
        if (value is null) at.Remove(keys[^1]);
        else at[keys[^1]] = JsonNode.Parse(value);
    }

    internal static Color Hex(string hex) => Color.FromBytes(Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16),
        Convert.ToByte(hex[5..7], 16), hex.Length > 7 ? Convert.ToByte(hex[7..9], 16) : (byte)255);

    public void Dispose() => _root.Delete(recursive: true);

    private static string ReadNeutral()
    {
        using Stream stream = typeof(ThemeFixture).Assembly.GetManifestResourceStream("NeutralTheme.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
