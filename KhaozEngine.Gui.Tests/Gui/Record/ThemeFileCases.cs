using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>What the reader of a theme takes from files, windows and names.</summary>
internal static class ThemeFileCases
{
    internal static string Refused(Action call)
    {
        try { call(); return "taken"; }
        catch (ThemeRefusedException error) { return error.Reason + (error.InnerException is null ? "" : " with its cause"); }
        catch (Exception error) { return error.GetType().Name; }
    }

    private static void Table(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture().WithDetail();
        ThemeDocument document = ThemeStack.Read(fixture.Theme.Library, CanvasRecordFixture.Detail);
        var table = new StringBuilder();
        ThemeTableRecord.Write(table, ThemeReader.Build(document, CanvasRecordFixture.Detail, true), document);
        var before = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (string line in table.ToString().TrimEnd('\n').Split('\n'))
            output.Append(line.Contains("-style-", StringComparison.Ordinal) ? Changed(line, before) : line).Append('\n');
    }

    /// <summary>Leaves out of a style every part that is the same in the state before it.</summary>
    private static string Changed(string line, Dictionary<string, JsonObject> before)
    {
        string[] fields = line.Split('\t');
        JsonObject look = JsonNode.Parse(fields[2])!.AsObject();
        before.TryGetValue(fields[1], out JsonObject? last);
        before[fields[1]] = look;
        IEnumerable<string> parts = look.Where(part => last is null || !JsonNode.DeepEquals(part.Value, last[part.Key])).Select(part => part.Key + "=" + part.Value!.ToJsonString());
        return fields[0] + "\t" + fields[1] + "\t" + string.Join('\t', parts);
    }

    private static void PngStarts(StringBuilder output)
    {
        void Try(string name, byte[] start)
        {
            bool read = PngHeader.TryRead(start, out uint width, out uint height);
            output.Append(CultureInfo.InvariantCulture, $"{name}\tread={read}\tsides={width},{height}\n");
        }
        byte[] Changed(int at, int value)
        {
            byte[] start = ThemeFixture.PngStart(300, 70_000);
            start[at] = (byte)value;
            return start;
        }
        for (int color = 0; color < 8; color++)
        {
            output.Append(CultureInfo.InvariantCulture, $"color={color}\tdepths=");
            for (int depth = 0; depth < 20; depth++)
            {
                byte[] start = Changed(24, depth);
                start[25] = (byte)color;
                output.Append(PngHeader.TryRead(start, out _, out _) ? '1' : '0');
            }
            output.Append('\n');
        }
        for (int at = 0; at < 16; at++) Try(FormattableString.Invariant($"wrong byte {at}"), Changed(at, 99));
        foreach (int value in (int[])[1, 2, 255])
        for (int at = 26; at < 33; at++) Try(FormattableString.Invariant($"byte {at} is {value}"), Changed(at, value));
        foreach (int side in (int[])[0, 1, int.MaxValue, int.MinValue, -1])
        {
            Try(FormattableString.Invariant($"width {side}"), ThemeFixture.PngStart(side, 7));
            Try(FormattableString.Invariant($"height {side}"), ThemeFixture.PngStart(7, side));
        }
        foreach (int length in (int[])[0, 1, 16, 32, 33]) Try(FormattableString.Invariant($"length {length}"), ThemeFixture.PngStart(5, 6)[..length]);
        Try("longer", [.. ThemeFixture.PngStart(5, 6), 1]);
    }

    private static void Screens(StringBuilder output)
    {
        foreach (float width in (float[])[0, -5, 1499, 1500, 1501, 1920, 2400, 3000, float.NaN, float.PositiveInfinity])
        foreach (float height in (float[])[0, 899, 900, 901, 1080, 1350, 2160, float.NaN])
        {
            output.Append(CultureInfo.InvariantCulture, $"window={width},{height}");
            foreach (float player in (float[])[1, .25f, .2f, 8, 9, 1.5f, 0, -1, float.NaN, float.PositiveInfinity])
            {
                float factor = ThemeScreen.Factor(width, height, player);
                output.Append('\t').Append(RecordBits.Float(factor)).Append(ThemeScreen.IsCompact(width, height, factor) ? " small" : "");
            }
            output.Append('\n');
        }
    }

    private static void Scales(StringBuilder output)
    {
        foreach (var (name, scales) in new[] { ("none", default), ("one", ThemePassScales.Identity), ("three", new ThemePassScales(1.5f, 2, 3)), ("first", new ThemePassScales(1.25f)) })
            output.Append(name).Append('\t').AppendJoin(',', Enum.GetValues<ThemePass>().Select(pass => RecordBits.Float(scales.PixelsPerUnit(pass)))).Append('\n');
        foreach (float scale in (float[])[0, -1, float.NaN, float.PositiveInfinity, float.Epsilon])
            output.Append(CultureInfo.InvariantCulture, $"scale={scale}\t").AppendJoin(',', Refused(() => _ = new ThemePassScales(scale)),
                Refused(() => _ = new ThemePassScales(1, scale)), Refused(() => _ = new ThemePassScales(1, 1, scale))).Append('\n');
    }

    private static void Names(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        var library = new ThemeLibrary();
        foreach (string? name in (string?[])[null, "", "plain", "a", "a-1", "A", "a.b", "-a", "a-", "a b", "a_b", new('a', 64), new('a', 65), "1a", "a"])
        {
            output.Append("name=").Append(name ?? "null").Append('\t').Append(Refused(() => library.Register(name!, fixture.Root)));
            output.Append('\t').Append(name is not null && library.TryFolder(name, out string folder) ? folder == fixture.Root : "absent").Append('\n');
        }
        output.Append("read=").AppendJoin(',', Refused(() => ThemeReader.Read(null!, "plain")), Refused(() => ThemeReader.Read(library, null!)), Refused(() => ThemeReader.Read(library, "nobody"))).Append('\n');
        foreach (string? folder in (string?[])[null, "", " "])
            output.Append("folder=").Append(folder ?? "null").Append('\t').Append(Refused(() => library.Register("other", folder!))).Append('\n');
        library.Register("here", Path.Combine(fixture.Root, "x", ".."));
        output.Append("whole=").Append(library.TryFolder("here", out string whole) && Path.TrimEndingDirectorySeparator(whole) == fixture.Root).Append('\n');
    }

    private static void Changes(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, json => ThemeFixture.Set(json, "pictures/a", """{"file":"deep/a.png","density":1}"""));
        fixture.WritePicture("deep/a.png", 5, 6);
        string path = Path.Combine(fixture.Folder(), "deep", "a.png");
        var old = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, old);
        var stamps = new List<ThemeFileStamp>();
        Theme theme = ThemeReader.Build(ThemeStack.Read(fixture.Library, ThemeFixture.Main, stamps), ThemeFixture.Main, false, stamps);
        output.Append("stamps=").AppendJoin(',', stamps.Select(stamp => stamp.File.RelativePath + ":" + stamp.Length.ToString(CultureInfo.InvariantCulture))).Append('\n');
        ThemeFile file = theme.Pictures[0].File;
        ThemeFileStamp first = file.Stamp();
        void Show(string name, ThemeFileStamp stamp)
        {
            ThemeFileStamp now = file.RefusedStamp(ThemeRefusal.FileEmpty);
            output.Append(CultureInfo.InvariantCulture, $"{name}\tcurrent={stamp.IsCurrent()}\tlength={now.Length}\ttime={now.LastWrite == old}\treason={now.Refusal}\tread=")
                .Append(Refused(() => file.ReadAll())).Append('\n');
        }
        Show("same", first);
        File.SetLastWriteTimeUtc(path, old.AddSeconds(2));
        Show("later", first);
        File.WriteAllBytes(path, new byte[40]);
        File.SetLastWriteTimeUtc(path, old);
        Show("longer", first);
        File.WriteAllBytes(path, []);
        File.SetLastWriteTimeUtc(path, old);
        Show("empty", first);
        Show("empty before", file.RefusedStamp(ThemeRefusal.FileEmpty));
        Show("another refusal before", file.RefusedStamp(ThemeRefusal.FileMissing));
        File.Delete(path);
        Show("gone", first);
        Show("gone before", file.RefusedStamp(ThemeRefusal.FileMissing));
        File.WriteAllBytes(path, ThemeFixture.PngStart(5, 6));
        File.SetLastWriteTimeUtc(path, old);
        Show("back", first);
        Show("back after a refusal", new(file, 0, default, ThemeRefusal.FileMissing));
        var start = new byte[50];
        output.Append(CultureInfo.InvariantCulture, $"start={file.ReadStart(start)},{file.ReadStart(start.AsSpan(0, 9))}\n");
        ThemeFile built = new ThemeFolder("plain", null).Find("default.ttf", ThemeLimit.FontBytes, new("plain"));
        output.Append(CultureInfo.InvariantCulture, $"built={built.Embedded},{file.Embedded}\tlength={built.Stamp().Length == DefaultFont.Bytes.Length}\tcurrent={built.Stamp().IsCurrent()}\n");
        var folder = new ThemeFolder(ThemeFixture.Main, fixture.Folder());
        ThemeFile Same(string name) => folder.Find(name, ThemeLimit.PictureBytes, new(ThemeFixture.Main));
        output.Append("paths=").AppendJoin(',', file.HasSamePath(Same("deep/a.png")), file.HasSamePath(Same("plain.ttf")), file.HasSamePath(built)).Append('\n');
    }

    private static void Refusals(StringBuilder output)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteFile("some.bin", new byte[40]);
        fixture.WriteFile("empty.bin", []);
        fixture.WriteFile("deep/in/Some.bin", new byte[40]);
        foreach (string path in (string[])["some.bin", "empty.bin", "Some.bin", "gone.bin", "deep", "deep/in", "deep/in/Some.bin", "deep/in/some.bin", "deep/gone/a", "some.bin/a", "deep\\in", "/some.bin",
            "../some.bin", "", "a/b/c/d/e/f/g/h", "a/b/c/d/e/f/g/h/i", new('a', 200), new('a', 201)])
        {
            var stamps = new List<ThemeFileStamp>();
            output.Append("path=").Append(path).Append('\t');
            try { output.Append("found ").Append(new ThemeFolder(ThemeFixture.Main, fixture.Folder()).Find(path, ThemeLimit.PictureBytes, new(ThemeFixture.Main), stamps).RelativePath); }
            catch (ThemeRefusedException error) { output.Append(CultureInfo.InvariantCulture, $"{error.Reason} {error.Limit} {error.Found}"); }
            output.Append("\tstamps=").AppendJoin(',', stamps.Select(stamp => FormattableString.Invariant($"{stamp.File.RelativePath} {(stamp.Refusal == ThemeRefusal.FileLetterCase ? "" : stamp.Length)} {stamp.Refusal}"))).Append('\n');
        }
        foreach (ThemeLimit limit in (ThemeLimit[])[ThemeLimit.ThemeBytes, ThemeLimit.FontBytes, ThemeLimit.PictureBytes])
        foreach (int more in (int[])[0, 1])
            output.Append(CultureInfo.InvariantCulture, $"length={limit}+{more}\t")
                .Append(Refused(() => ThemeFile.CheckLength((long)ThemeLimits.Maximum(limit) + more, limit, "a", new(ThemeFixture.Main)))).Append('\n');
        output.Append("plain=").AppendJoin(',', Refused(() => new ThemeFolder("plain", null).Find("default.ttf", ThemeLimit.PictureBytes, new("plain"))),
            Refused(() => new ThemeFolder("plain", null).Find("other.ttf", ThemeLimit.FontBytes, new("plain")))).Append('\n');
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
    [
        ("the whole detail theme", Table), ("starts of a PNG", PngStarts), ("size of a window", Screens), ("scales of a pass", Scales), ("names of themes", Names),
        ("a file that changes", Changes), ("paths that are refused", Refusals),
    ];
}
