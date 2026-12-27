using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Serialization;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterCodecTests
{
    static readonly MapDocumentLoadOptions LoadOptions = CreateLoadOptions();
    static readonly JsonSerializerOptions ReadOptions = MapDocumentFile.CreateOptions(LoadOptions.Registry, write: false);

    static MapDocumentLoadOptions CreateLoadOptions()
    {
        var options = new MapDocumentLoadOptions();
        options.Migrations.Clear();
        return options;
    }

    [Fact]
    public void Water_normal_form_and_both_root_digests_match_the_reference_trace()
    {
        string folder = Path.Combine(Path.GetTempPath(), "khaoz-map-water-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var groups = new StringBuilder();
            var rows = new StringBuilder();
            foreach (bool manifest in new[] { false, true })
                foreach (string kind in new[] { "valid", "member", "byte" })
                    Trace(folder, manifest, kind, groups, rows);
            Compare("water-groups.tsv", groups.ToString());
            Compare("water-rows.tsv", rows.ToString());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Water_boundary_and_first_refusal_rows_match_the_reference()
    {
        string folder = Path.Combine(Path.GetTempPath(), "khaoz-map-water-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Compare("water-directed-answers.tsv", Directed(folder));
            if (Environment.GetEnvironmentVariable("KE_WATER_PRIVATE_INPUT") is { } input &&
                Environment.GetEnvironmentVariable("KE_WATER_PRIVATE_OUTPUT") is { } output)
                WritePrivateWater(input, output);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    static void WritePrivateWater(string input, string output)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(input));
        using var file = File.Create(output);
        if (!document.RootElement.TryGetProperty("water", out JsonElement value)) return;
        using var writer = new Utf8JsonWriter(file, MapJsonTextOptions.IndentedWriter with { Indented = false });
        MapWaterJson.Write(writer, MapWaterJson.Read(value));
    }

    static string Directed(string folder)
    {
        var rows = new StringBuilder();
        string basis = File.ReadAllText(Fixture("water-base.tsv")).TrimEnd();
        foreach (string line in File.ReadLines(Fixture("water-directed.tsv")))
        {
            string[] cells = line.Split('\t');
            string input = basis;
            for (int i = 1; i < cells.Length; i += 2)
            {
                int start = input.IndexOf(cells[i], StringComparison.Ordinal);
                Assert.True(start >= 0, cells[0]);
                string value = i + 1 < cells.Length ? cells[i + 1] : "";
                input = input.Remove(start, cells[i].Length).Insert(start, value);
            }
            foreach (bool manifest in new[] { false, true })
                rows.Append(manifest ? "manifest" : "document").Append('\t').Append(cells[0]).Append('\t')
                    .Append(Answer(Encoding.UTF8.GetBytes(input), folder, manifest)).Append('\n');
        }
        return rows.ToString();
    }

    static void Trace(string folder, bool manifest, string kind, StringBuilder groups, StringBuilder rows)
    {
        var elapsed = Stopwatch.StartNew();
        bool valid = kind == "valid";
        bool member = kind == "member";
        int count = member ? 2000 : 1000;
        var all = new StringBuilder();
        string group = (manifest ? "manifest/" : "document/") + kind;
        int accepted = 0;
        int workers = Math.Clamp(Environment.ProcessorCount, 1, 4);
        var answers = new string[count];
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
        {
            string libraryFolder = Path.Combine(folder, worker.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(libraryFolder);
            for (int index = worker; index < count; index += workers)
                answers[index] = Answer(MapWaterCases.Input(kind, (uint)index), libraryFolder, manifest);
        });
        for (int index = 0; index < count; ++index)
        {
            string answer = answers[index];
            if (answer.StartsWith("D|", StringComparison.Ordinal)) ++accepted;
            var line = $"{index}\t{answer}\n";
            all.Append(line);
            if (index % (valid ? 29 : 97) == 0) rows.Append(group).Append('\t').Append(line);
        }
        if (valid) Assert.Equal(count, accepted);
        groups.Append(group).Append('\t').Append(count).Append('\t').Append(accepted).Append('\t')
            .Append(Hash(all.ToString())).Append('\n');
        if (Environment.GetEnvironmentVariable("KE_WATER_TRACE") is { } dump)
        {
            File.WriteAllText(Path.Combine(dump, group.Replace('/', '-') + ".managed"), all.ToString());
            File.AppendAllText(Path.Combine(dump, "managed-times.tsv"), $"{group}\t{elapsed.Elapsed.TotalSeconds:F3}\n");
        }
    }

    static string Answer(byte[] bytes, string folder, bool manifest)
    {
        try
        {
            MapDocument doc;
            if (manifest)
            {
                File.WriteAllBytes(Path.Combine(folder, "map.json"), bytes);
                doc = MapTiledFile.ReadManifest(folder, LoadOptions, out _);
            }
            else
            {
                using var reader = new StreamReader(new MemoryStream(bytes));
                doc = MapDocumentFile.LoadText(reader.ReadToEnd(), LoadOptions);
            }
            return Accepted(doc);
        }
        catch (MapDocumentException ex) when (ex.Findings is null)
        {
            return MapRootReference.Refused(ex);
        }
        catch (MapDocumentException)
        {
            using var reader = new StreamReader(new MemoryStream(bytes));
            MapDocument doc = Jsonc.ParseNode(reader.ReadToEnd())!
                .Deserialize<MapDocument>(ReadOptions)!;
            return Accepted(doc);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException
            or KeyNotFoundException or NotSupportedException or OverflowException)
        {
            return MapRootReference.Refused(new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ex.Message));
        }
    }

    static string Accepted(MapDocument doc) =>
        $"D|{doc.Water?.Digest() ?? "-"}|{MapDocumentHash.OfManifest(doc, LoadOptions.Registry)}|{MapSurfaceSemantics.RootDigest(doc)}";

    static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name);

    static void Compare(string name, string actual)
    {
        if (Environment.GetEnvironmentVariable("KE_WATER_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, name), actual);
        else
            Assert.Equal(File.ReadAllText(Fixture(name)).ReplaceLineEndings("\n"), actual);
    }
}
