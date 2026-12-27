using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Serialization;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabBlockTests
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
    public void Prefab_blocks_and_root_digests_match_the_managed_reference()
    {
        string folder = Path.Combine(Path.GetTempPath(), "khaoz-map-prefab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var actual = new StringBuilder();
            foreach (string line in File.ReadLines(Fixture("prefab-roots.tsv")).Concat(File.ReadLines(Fixture("prefab-directed.tsv"))))
            {
                string[] cells = line.Split('\t');
                foreach (bool manifest in new[] { false, true })
                    actual.Append(cells[0]).Append('\t').Append(manifest ? "manifest" : "document").Append('\t')
                        .Append(Answer(Encoding.UTF8.GetBytes(cells[1]), folder, manifest)).Append('\n');
            }
            Compare("prefab-answers.tsv", actual.ToString());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Seeded_prefab_blocks_match_managed_root_reads()
    {
        string folder = Path.Combine(Path.GetTempPath(), "khaoz-map-prefab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var sources = File.ReadAllLines(Fixture("prefab-roots.tsv")).Select(line => line.Split('\t'))
            .Select(cells => (Name: cells[0], Document: JsonDocument.Parse(cells[1]))).ToArray();
        try
        {
            var groups = new StringBuilder();
            var rows = new StringBuilder();
            foreach (bool manifest in new[] { false, true })
            foreach (string kind in new[] { "valid", "member", "byte" })
            {
                string group = (manifest ? "manifest/" : "document/") + kind;
                var answers = new string[kind == "member" ? 2000 : 1000];
                int workers = Math.Clamp(Environment.ProcessorCount, 1, 4);
                Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
                {
                    string work = Path.Combine(folder, worker.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(work);
                    for (int i = worker; i < answers.Length; i += workers)
                    {
                        const int interval = 10;
                        int slot = i % interval;
                        int basisIndex = slot < 4 ? slot + 1 : 0;
                        if (basisIndex == 4) basisIndex += i / interval % (sources.Length - basisIndex);
                        var basis = sources[basisIndex];
                        byte[] input = MapPrefabBlockCases.Input(basis.Document.RootElement, basis.Name, kind, i);
                        answers[i] = Answer(input, work, manifest);
                    }
                });
                int accepted = answers.Count(answer => answer.StartsWith("D|", StringComparison.Ordinal));
                var all = new StringBuilder();
                for (int i = 0; i < answers.Length; ++i)
                {
                    string row = $"{i}\t{answers[i]}\n";
                    all.Append(row);
                    if (i % 37 == 0) rows.Append(group).Append('\t').Append(row);
                }
                groups.Append(group).Append('\t').Append(answers.Length).Append('\t').Append(accepted)
                    .Append('\t').Append(Hash(all.ToString())).Append('\n');
                if (Environment.GetEnvironmentVariable("KE_MAP_PREFAB_TRACE") is { } trace)
                    File.WriteAllText(Path.Combine(trace, group.Replace('/', '-') + ".managed"), all.ToString());
                if (kind == "valid") Assert.Equal(answers.Length, accepted);
            }
            Compare("prefab-groups.tsv", groups.ToString());
            Compare("prefab-rows.tsv", rows.ToString());
        }
        finally
        {
            foreach (var source in sources) source.Document.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }

    static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static string Answer(byte[] bytes, string folder, bool manifest)
    {
        string? text = null;
        try
        {
            MapDocument doc;
            try
            {
                if (manifest)
                {
                    File.WriteAllBytes(Path.Combine(folder, "map.json"), bytes);
                    doc = MapTiledFile.ReadManifest(folder, LoadOptions, out _);
                }
                else doc = MapDocumentFile.LoadText(text = ReadText(bytes), LoadOptions);
            }
            catch (MapDocumentException ex) when (ex.Findings is not null)
            {
                // A whole-document finding is past codec admission. Read the admitted DTO to get its digests.
                doc = Jsonc.ParseNode(text ?? ReadText(bytes))!.Deserialize<MapDocument>(ReadOptions)!;
            }
            return $"D|{Digest(doc.Prefabs)}|{Digest(doc.BuildingIntent)}|{Digest(doc.NativeResourceTransforms)}|" +
                $"{RootDigest(() => MapDocumentHash.OfManifest(doc, LoadOptions.Registry))}|{RootDigest(() => MapSurfaceSemantics.RootDigest(doc))}";
        }
        catch (MapDocumentException ex)
        {
            return MapRootReference.Refused(ex);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException
            or KeyNotFoundException or NotSupportedException or OverflowException or NullReferenceException)
        {
            return MapRootReference.Refused(new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ex.Message));
        }
    }

    // The two digests are asked apart, so each one reports its own refusal.
    static string RootDigest(Func<string> compute)
    {
        try { return compute(); }
        catch (MapDocumentException ex) { return "refused:" + MapRootReference.Refused(ex); }
        catch (JsonException ex)
        {
            return "refused:" + MapRootReference.Refused(
                new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ex.Message) { FieldPath = ex.Path });
        }
    }

    static string ReadText(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    static string Digest<T>(T? value) where T : class
    {
        if (value is null) return "-";
        using var encoded = new MemoryStream();
        using (var writer = new Utf8JsonWriter(encoded)) MapPrefabJson.Write(writer, value);
        return Convert.ToHexStringLower(SHA256.HashData(encoded.GetBuffer().AsSpan(0, checked((int)encoded.Length))));
    }

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name);

    static void Compare(string name, string actual)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_PREFAB_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, name), actual);
        else
            Assert.Equal(File.ReadAllText(Fixture(name)).ReplaceLineEndings("\n"), actual);
    }
}
