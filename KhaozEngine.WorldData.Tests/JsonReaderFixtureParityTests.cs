using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class JsonReaderFixtureParityTests
{
    [Fact]
    public void NumberRangesAndRefusalsMatchSystemTextJson() => AssertFixture("number-read.txt", NumberRows());

    [Fact]
    public void MemberOrderAndLookupMatchSystemTextJson() => AssertFixture("member-read.txt", MemberRows());

    internal static string NumberRows()
    {
        string[] magnitudes =
        [
            "7.006492321624085e-46", "7.006492321624086e-46",
            "2.4703282292062327e-324", "2.4703282292062328e-324",
            "3.4028235677973366e38", "3.4028235677973367e38",
            "1.7976931348623158e308", "1.7976931348623159e308",
        ];
        string[] invalid = ["", " 1", "+1", "-", "1.", "1e+", "01", "1x", "1e1e2", "1 2", "1,2", "-1e4000 2"];
        var rows = new StringBuilder();
        foreach (string token in magnitudes.SelectMany(value => new[] { value, "-" + value }).Concat(invalid))
        {
            (string single, string wide) = ReadNumber(token);
            rows.Append(token).Append('\t').Append(single).Append('\t').Append(wide).Append('\n');
        }

        return rows.ToString();
    }

    internal static string MemberRows()
    {
        const string source = """{"x":1,"X":2,"x":3,"I":4,"s":5,"\u0131":6,"\u017F":7,"\u212A":8,"":9,"a\u0000B":10,"A\u0000b":11}""";
        using var document = JsonDocument.Parse(source);
        JsonElement root = document.RootElement;
        var rows = new StringBuilder().Append(source).Append('\n');

        void Append(string policy, string name, string expected) => rows.Append(policy).Append('\t')
            .Append(Convert.ToHexString(Encoding.UTF8.GetBytes(name))).Append('\t').Append(expected).Append('\n');

        foreach (JsonProperty member in root.EnumerateObject())
            Append("ordered", member.Name, member.Value.GetRawText());

        Append("last", "x", root.GetProperty("x").GetRawText());
        foreach (string key in new[] { "X", "i", "\u0131", "", "a\0B", "a\0b" })
            Append("exact", key, root.TryGetProperty(key, out JsonElement value) ? value.GetRawText() : "missing");

        foreach (string key in new[] { "x", "X", "i" })
            Append("unique", key, Lookup(root, key, StringComparison.Ordinal, refuseDuplicates: true));

        foreach (string key in new[] { "X", "i", "S", "k", "a\0b" })
            Append("ignore-case", key, Lookup(root, key, StringComparison.OrdinalIgnoreCase, refuseDuplicates: false));

        foreach (string key in new[] { "X", "i", "S" })
            Append("ignore-case-unique", key, Lookup(root, key, StringComparison.OrdinalIgnoreCase, refuseDuplicates: true));

        return rows.ToString();
    }

    private static (string Single, string Wide) ReadNumber(string token)
    {
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(token);
            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.Number || reader.TokenStartIndex != 0)
                return ("malformed", "malformed");
            if (reader.BytesConsumed != bytes.Length)
                return ("partial", "partial");

            return (
                BitConverter.SingleToUInt32Bits(reader.GetSingle()).ToString("X8", CultureInfo.InvariantCulture),
                BitConverter.DoubleToUInt64Bits(reader.GetDouble()).ToString("X16", CultureInfo.InvariantCulture));
        }
        catch (JsonException)
        {
            return ("malformed", "malformed");
        }
    }

    private static string Lookup(JsonElement root, string key, StringComparison comparison, bool refuseDuplicates)
    {
        string? value = null;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, key, comparison))
                continue;
            if (value is not null && refuseDuplicates)
                return "duplicate";

            value = property.Value.GetRawText();
        }

        return value ?? "missing";
    }

    private static void AssertFixture(string name, string expected)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "json", name);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(path));
    }
}
