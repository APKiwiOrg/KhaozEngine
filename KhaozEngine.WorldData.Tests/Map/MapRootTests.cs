using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapRootTests
{
    [Fact]
    public void RootAnswersMatchNativeFixture()
    {
        var answers = new StringBuilder();
        foreach (string line in File.ReadLines(Fixture("root-cases.tsv")).Skip(1))
        {
            string[] fields = line.Split('\t', 3);
            answers.Append(fields[0]).Append('\t')
                .Append(MapRootReference.Answer(Expand(fields[2]), fields[1] == "manifest")).Append('\n');
        }

        string? output = Environment.GetEnvironmentVariable("KE_MAP_ROOT_OUTPUT");
        if (!string.IsNullOrEmpty(output))
        {
            File.WriteAllText(Path.Combine(output, "root-answers.tsv"), answers.ToString());
            return;
        }
        Assert.Equal(File.ReadAllText(Fixture("root-answers.tsv")).ReplaceLineEndings("\n"), answers.ToString());
    }

    // The same placeholders as the native driver.
    static byte[] Expand(string text)
    {
        text = text.Replace("@HEAD@", "\"formatVersion\":9,\"id\":\"m\",\"bounds\":{\"minX\":0,\"minZ\":0,\"maxX\":64,\"maxZ\":64},\"terrain\":{}", StringComparison.Ordinal)
            .Replace("@H@", new string('a', 64), StringComparison.Ordinal)
            .Replace("@NL@", "\n", StringComparison.Ordinal);
        if (text.StartsWith("@UTF16@", StringComparison.Ordinal))
            return [0xff, 0xfe, .. Encoding.Unicode.GetBytes(text[7..])];
        byte[][] pieces = text.Split("@BADUTF8@").Select(Encoding.UTF8.GetBytes).ToArray();
        byte[] bytes = pieces.Skip(1).Aggregate(pieces[0], (all, next) => [.. all, 0xc0, 0xaf, .. next]);
        return text.StartsWith("@BOM@", StringComparison.Ordinal) ? [0xef, 0xbb, 0xbf, .. bytes.AsSpan(5)] : bytes;
    }
}
