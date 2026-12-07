using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class JsonFixtureParityTests
{
    private const int SampleCount = 20_000;
    private static readonly string FixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "json");

    [Fact]
    public void FixturesMatchSystemTextJson()
    {
        foreach ((string file, string expected) in GenerateFixtures())
            Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(Path.Combine(FixtureDirectory, file)));

        foreach (bool indented in new[] { false, true })
        {
            byte[] fixture = File.ReadAllBytes(Path.Combine(FixtureDirectory, SampleFile(indented)));
            byte[] actual = Encoding.UTF8.GetBytes(Render(TileWorldOptions(indented), WriteSample));
            Assert.Equal(fixture, actual);
        }

        foreach (string value in StringCases())
        {
            string embedded = "\"" + JavaScriptEncoder.Default.Encode(value) + "\"";
            Assert.Equal(embedded, Render(MapDocOptions(false), writer => writer.WriteStringValue(value)));
        }
    }

    [Fact]
    public void FloatTextParsesBackToTheSameBits()
    {
        string[] rows = File.ReadAllLines(Path.Combine(FixtureDirectory, "numbers-float.txt"));
        Assert.True(rows.Length >= SampleCount);
        foreach (string row in rows)
        {
            int separator = row.IndexOf('\t');
            uint expected = uint.Parse(row.AsSpan(0, separator), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            float value = JsonSerializer.Deserialize<float>(row.AsSpan(separator + 1));
            Assert.Equal(expected, BitConverter.SingleToUInt32Bits(value));
        }
    }

    internal static Dictionary<string, string> GenerateFixtures()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["numbers-float.txt"] = FloatRows(),
            ["numbers-double.txt"] = DoubleRows(),
            ["strings.txt"] = StringRows(),
        };

        foreach (bool indented in new[] { false, true })
            fixtures.Add(SampleFile(indented), Render(MapDocOptions(indented), WriteSample));

        return fixtures;
    }

    private static string FloatRows()
    {
        float[] special =
        [
            0f, -0f, float.Epsilon, -float.Epsilon, float.MaxValue, float.MinValue,
            1.17549435E-38f, 0.1f, -0.1f, 1f, 1.2345678f, 16777216f, 16777218f,
        ];
        float[] powers = [0.00001f, 0.0001f, 1E+07f, 1E+08f, 1E+09f];
        var rows = new StringBuilder();
        void Append(float value) => rows.Append(BitConverter.SingleToUInt32Bits(value).ToString("X8", CultureInfo.InvariantCulture))
            .Append('\t').Append(Render(MapDocOptions(false), writer => writer.WriteNumberValue(value))).Append('\n');

        foreach (float value in special)
            Append(value);

        foreach (float power in powers)
        {
            Append(float.BitDecrement(power));
            Append(power);
            Append(float.BitIncrement(power));
        }

        var random = new Random(0x7BE92D17);
        Span<byte> bits = stackalloc byte[sizeof(float)];
        for (int count = 0; count < SampleCount;)
        {
            random.NextBytes(bits);
            float value = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(bits));
            if (!float.IsFinite(value))
                continue;

            Append(value);
            count++;
        }

        return rows.ToString();
    }

    private static string DoubleRows()
    {
        double[] special =
        [
            0d, -0d, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue,
            2.2250738585072014E-308, 0.1, -0.1, 1, 1.2345678901234567, 9007199254740992, 1E+23,
        ];
        double[] powers = [0.00001, 0.0001, 1E+15, 1E+16, 1E+17];
        var rows = new StringBuilder();
        void Append(double value) => rows.Append(BitConverter.DoubleToUInt64Bits(value).ToString("X16", CultureInfo.InvariantCulture))
            .Append('\t').Append(Render(MapDocOptions(false), writer => writer.WriteNumberValue(value))).Append('\n');

        foreach (double value in special)
            Append(value);

        foreach (double power in powers)
        {
            Append(double.BitDecrement(power));
            Append(power);
            Append(double.BitIncrement(power));
        }

        var random = new Random(0x65DCFA21);
        Span<byte> bits = stackalloc byte[sizeof(double)];
        for (int count = 0; count < SampleCount;)
        {
            random.NextBytes(bits);
            double value = BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(bits));
            if (!double.IsFinite(value))
                continue;

            Append(value);
            count++;
        }

        return rows.ToString();
    }

    private static IEnumerable<string> StringCases()
    {
        yield return "";
        yield return string.Create(128, 0, static (span, _) =>
        {
            for (int i = 0; i < span.Length; ++i)
                span[i] = (char)i;
        });
        yield return "</script>&'+`=\"\\/";
        yield return "caf\u00e9 \u4e16\u754c";
        yield return "\u0080\u07ff\u0800\ud7ff\ue000\uffff\u2028\u2029";
        yield return "\U00010000\U0001f680\U0010ffff";
        yield return "before\ud800 after";
        yield return "before\udfff after";
        yield return "\ud800\ud800\udc00\udc00";
        yield return "\ufffd";
    }

    private static string StringRows()
    {
        var rows = new StringBuilder();
        foreach (string value in StringCases())
        {
            foreach (char unit in value)
                rows.Append(((ushort)unit).ToString("X4", CultureInfo.InvariantCulture));

            rows.Append('\t').Append(Convert.ToHexString(Encoding.UTF8.GetBytes(value))).Append('\t')
                .Append(Render(MapDocOptions(false), writer => writer.WriteStringValue(value))).Append('\n');
        }

        return rows.ToString();
    }

    private static JsonWriterOptions MapDocOptions(bool indented) => indented
        ? new() { Indented = true, NewLine = "\n" }
        : new() { SkipValidation = true };

    private static JsonWriterOptions TileWorldOptions(bool indented) => new() { Indented = indented, NewLine = "\n" };

    private static string SampleFile(bool indented) => indented ? "canonical-indented.json" : "canonical-compact.json";

    private static void WriteSample(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("label<", "tile + \U0001f680");
        writer.WriteStartArray("tiles");
        writer.WriteStartObject();
        writer.WriteNumber("tileX", -2);
        writer.WriteNumber("tileZ", 3u);
        writer.WriteStartArray("deltas");
        writer.WriteNumberValue(-0f);
        writer.WriteNumberValue(0.1f);
        writer.WriteNumberValue(1E+17);
        writer.WriteEndArray();
        writer.WriteBoolean("active", true);
        writer.WriteNull("optional");
        writer.WriteEndObject();
        writer.WriteStartObject();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteStartArray("empty");
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string Render(JsonWriterOptions options, Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, options);
        write(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
