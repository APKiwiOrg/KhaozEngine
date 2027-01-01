using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace KhaozEngine.Tests.Gui;

internal static class RecordGolden
{
    internal const string Renew = "KE_UI_RECORD_RENEW";

    internal static string? Check(string name, string actual, Func<string, string>? expand = null)
    {
        if (Environment.GetEnvironmentVariable(Renew) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var stream = File.Create(Path.Combine(folder, name + ".txt.gz"));
            using var gzip = new GZipStream(stream, CompressionLevel.SmallestSize);
            using var writer = new StreamWriter(gzip, new UTF8Encoding(false));
            writer.Write(actual);
            return $"{name}: renewed. Rebuild and run without {Renew}.";
        }

        using var packed = CanvasRecordFixture.Open(name + ".txt.gz");
        using var inflater = new GZipStream(packed, CompressionMode.Decompress);
        using var reader = new StreamReader(inflater, Encoding.UTF8);
        string expected = reader.ReadToEnd();
        return expand is null || expected == actual ? Difference(name, expected, actual) :
            Difference(name, expand(expected), expand(actual));
    }

    internal static string? Difference(string name, string expected, string actual)
    {
        if (expected == actual) return null;
        string[] oldLines = expected.Split('\n'), newLines = actual.Split('\n');
        string scenario = "";
        int row = 0, group = 0;
        for (int i = 0; i < Math.Max(oldLines.Length, newLines.Length); i++)
        {
            string old = i < oldLines.Length ? oldLines[i] : "<end>";
            string seen = i < newLines.Length ? newLines[i] : "<end>";
            if (old != seen)
            {
                string[] before = old.Split('\t'), after = seen.Split('\t');
                var changes = Enumerable.Range(0, Math.Max(before.Length, after.Length))
                    .Select(j => (Old: j < before.Length ? before[j] : "<absent>", New: j < after.Length ? after[j] : "<absent>"))
                    .Where(change => change.Old != change.New)
                    .Select(change => $"  {change.Old}  ->  {change.New}");
                return $"{name} {scenario}, group {group}, row {row + 1} (line {i + 1})\n" + string.Join('\n', changes);
            }
            if (seen.StartsWith("case=", StringComparison.Ordinal)) { scenario = seen; group = 0; row = 0; }
            if (seen.StartsWith("group=", StringComparison.Ordinal)) { group++; row = 0; }
            if (seen.StartsWith("kind=", StringComparison.Ordinal)) row++;
        }
        throw new InvalidOperationException("Missing record difference.");
    }
}
