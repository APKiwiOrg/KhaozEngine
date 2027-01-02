using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeReaderRecordTests : RecordTest
{
    private static readonly RecordLines Lines = new("theme-reader-record-v1", "theme-reader-dictionary-v1");

    [Fact]
    public void Reader_answers_match_the_collected_theme_files()
    {
        using var archive = CanvasRecordFixture.Open("ReaderInputs.json.gz");
        using var gzip = new GZipStream(archive, CompressionMode.Decompress);
        var corpus = JsonSerializer.Deserialize<ReaderCorpus>(gzip)!;
        Assert.NotEmpty(corpus.Cases);
        ThemeFixture[] fixtures = Unpack(corpus);
        string first, second;
        try
        {
            first = Record(corpus, fixtures, reverse: false);
            second = Record(corpus, fixtures, reverse: true);
        }
        finally
        {
            foreach (var fixture in fixtures) fixture.Dispose();
        }
        string? reordered = RecordGolden.Difference("Reader reordered", first, second);
        Assert.True(reordered is null, reordered);
        string? difference = RecordGolden.Check("Reader", Lines.Pack(first), Lines.Expand);
        Assert.True(difference is null, difference);
    }

    private static ThemeFixture[] Unpack(ReaderCorpus corpus)
    {
        var filesById = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, blob) in corpus.Blobs)
            filesById.Add(id, Bytes(blob));
        return Array.ConvertAll(corpus.Cases, packed =>
        {
            var fixture = new ThemeFixture();
            var files = Array.ConvertAll(packed.Files, file => new ReaderFile(file.Name, filesById[file.Blob]));
            new ReaderInput(packed.Theme, packed.Notices, packed.Folders, files).Replay(fixture);
            return fixture;
        });
    }

    private static string Record(ReaderCorpus corpus, ThemeFixture[] fixtures, bool reverse)
    {
        var records = new string[corpus.Cases.Length];
        for (int index = 0; index < records.Length; index++)
        {
            int i = reverse ? records.Length - index - 1 : index;
            records[i] = RecordCase(corpus, fixtures, i);
        }
        return "theme-reader-record-v1\n" + string.Concat(records) + RecordFontRefusals() + RecordUnknownFields();
    }

    private static string RecordCase(ReaderCorpus corpus, ThemeFixture[] fixtures, int i)
    {
        var packed = corpus.Cases[i];
        var output = new StringBuilder();
        output.Append("case=").Append(i).Append('/').Append(packed.Theme).Append('\n');
        try
        {
            var document = ThemeStack.Read(fixtures[i].Library, packed.Theme);
            var theme = ThemeReader.Build(document, packed.Theme, packed.Notices);
            ThemeTableRecord.Write(output, theme, document);
        }
        catch (ThemeRefusedException error)
        {
            WriteRefusal(output, error);
        }
        return output.ToString();
    }

    internal static void WriteRefusal(StringBuilder output, ThemeRefusedException error) =>
        ThemeTableRecord.Line(output, "refusal", error.Theme, new
        {
            reason = error.Reason.ToString(), error.File, error.Part, error.Name, error.State, error.Field,
            error.Value, error.Line, error.Column, limit = error.Limit?.ToString(), error.Minimum, error.Maximum, error.Found
        });

    private static string RecordFontRefusals()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(ThemeFixture.Main, json =>
        {
            ThemeFixture.Set(json, "icons/font", "\"plain\"");
            ThemeFixture.Set(json, "icons/names/mark", "\"e123\"");
        });
        var output = new StringBuilder("case=font/decode\n");
        WriteRefusal(output, Assert.Throws<ThemeRefusedException>(() => { using var prepared = fixture.Prepare(); }));
        fixture.WriteRenderableFont();
        output.Append("case=font/icon\n");
        WriteRefusal(output, Assert.Throws<ThemeRefusedException>(() => { using var prepared = fixture.Prepare(); }));
        return output.ToString();
    }

    private static string RecordUnknownFields()
    {
        using var fixture = new CanvasRecordFixture();
        using var source = CanvasRecordFixture.Open("theme.json");
        var original = JsonNode.Parse(source)!.AsObject();
        string[] parents =
        [
            "fonts/primary", "icons", "texts/text", "texts/text/outline", "pictures/iron", "pictures/flare/frames",
            "styles/record.button/rest/content", "styles/record.button/rest/shadow/0",
            "styles/record.button/rest/fill", "styles/record.button/rest/light",
            "styles/box/rest/border", "styles/box/focus/border",
        ];
        var output = new StringBuilder();
        foreach (string parent in parents)
        {
            var theme = original.DeepClone().AsObject();
            JsonNode? at = theme;
            foreach (string key in parent.Split('/'))
                at = at is JsonArray list ? list[int.Parse(key, CultureInfo.InvariantCulture)] : at![key];
            at!["unknown"] = 1;
            fixture.Theme.WriteTheme(theme);
            output.Append("case=unknown/").Append(parent).Append('\n');
            WriteRefusal(output, Assert.Throws<ThemeRefusedException>(() => ThemeReader.Read(fixture.Theme.Library, ThemeFixture.Main)));
        }
        return output.ToString();
    }

    private static byte[] Bytes(PackedBlob blob) => blob switch
    {
        { FontZeros: 0 } => DefaultFont.Bytes,
        { FontZeros: 1 } => [.. DefaultFont.Bytes, 0],
        { Text: { } text } => Encoding.UTF8.GetBytes(text),
        { Binary: { } bytes } => bytes,
        _ => throw new InvalidDataException("Reader fixture blob has no data.")
    };

    private sealed record ReaderCorpus(Dictionary<string, PackedBlob> Blobs, PackedReaderInput[] Cases);
    private sealed record PackedBlob(string? Text, byte[]? Binary, int? FontZeros);
    private sealed record PackedReaderInput(string Theme, bool Notices, string[] Folders, PackedReaderFile[] Files);
    private sealed record PackedReaderFile(string Name, string Blob);
}
