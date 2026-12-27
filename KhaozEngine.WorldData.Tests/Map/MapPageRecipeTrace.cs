using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Storage;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPageRecipeTrace
{
    internal static string Groups()
    {
        var results = new StringBuilder();
        string directoryTemplate = "", indexTemplate = "";
        var generator = new Generator();
        foreach (string line in File.ReadLines(Fixture("pages-recipes.tsv")).Skip(1))
        {
            string[] fields = line.Split('\t', 5);
            string tag = fields[0], rule = fields[3], source = fields[4];
            bool directory = fields[1] == "d";
            int count = int.Parse(fields[2], CultureInfo.InvariantCulture);
            if (tag == "directory") directoryTemplate = source;
            if (tag == "index") indexTemplate = source;
            if (source.StartsWith("@WIDE", StringComparison.Ordinal))
                source = Wide(directory ? directoryTemplate : indexTemplate, directory, source == "@WIDE256@" ? 256 : 257);

            var cases = new StringBuilder();
            string sample = "";
            for (int i = 0; i < count; i++)
            {
                uint seed = generator.Next();
                string surface = FormattableString.Invariant($"s{seed % 8192U}");
                MapSlotRect rect = rule switch
                {
                    "wide" => new(0, 0, 256, 1),
                    "empty-rect" => new(0, 0, 0, 2),
                    _ => new(0, 0, 2, 2)
                };
                int entries = rule switch { "two" => 2, "zero" => 0, "wide" => 256, _ => 1 };
                byte[] bytes = Expand(source, seed, surface);
                string result = directory ? Directory(bytes, new(surface, rect, Name(0)))
                    : Index(bytes, surface, new(rect, Name(0), entries));
                if (i == 0) sample = result;
                cases.Append(result).Append('\n');
            }
            results.Append(Group(tag, count, cases, sample));
        }
        return results.ToString();
    }

    static byte[] Expand(string text, uint value, string surface)
    {
        if (text == "@EMPTY@") return [];
        if (text == "@OVERSIZE@")
            return Enumerable.Repeat((byte)' ', MapSurfaceStorageLayout.MaxPageBytes + 1).ToArray();
        if (text.Contains("@METADATA@", StringComparison.Ordinal))
            text = text.Replace("@METADATA@", "[" + string.Join(',', Enumerable.Repeat("0", MapSurfaceStorageLayout.MaxPageBytes / 24 + 1)) + "]", StringComparison.Ordinal);
        text = text.Replace("@S@", surface, StringComparison.Ordinal)
            .Replace("@Y@", (value % 100_001U).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@H@", Name(value)[56..], StringComparison.Ordinal)
            .Replace("@BOM@", "\ufeff", StringComparison.Ordinal);
        if (!text.Contains("@BADUTF8@", StringComparison.Ordinal))
            return Encoding.UTF8.GetBytes(text);
        string[] pieces = text.Split("@BADUTF8@", StringSplitOptions.None);
        return [.. Encoding.UTF8.GetBytes(pieces[0]), 0xc0, 0xaf, .. Encoding.UTF8.GetBytes(pieces[1])];
    }

    static string Wide(string source, bool directory, int count)
    {
        string field = directory ? "\"pages\":[" : "\"entries\":[";
        int begin = source.IndexOf(field, StringComparison.Ordinal) + field.Length;
        string seed = source[begin..^2];
        var result = new StringBuilder(source[..begin].Replace(
            "\"maxXExclusive\":2,\"maxZExclusive\":2", "\"maxXExclusive\":256,\"maxZExclusive\":1", StringComparison.Ordinal));
        for (int slot = 0; slot < count; slot++)
        {
            if (slot != 0) result.Append(',');
            int min = directory ? slot : slot * 64;
            string item = seed.Replace("\"minX\":0,\"minZ\":0,\"maxXExclusive\":1",
                FormattableString.Invariant($"\"minX\":{min},\"minZ\":0,\"maxXExclusive\":{min + 1}"), StringComparison.Ordinal);
            if (!directory)
                item = item.Replace("\"slotX\":\"0\",\"slotZ\":\"0\"",
                    FormattableString.Invariant($"\"slotX\":\"{slot}\",\"slotZ\":\"0\""), StringComparison.Ordinal);
            result.Append(item);
        }
        return result.Append("]}").ToString();
    }
}
