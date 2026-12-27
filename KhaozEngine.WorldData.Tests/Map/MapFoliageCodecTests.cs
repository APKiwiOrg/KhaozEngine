using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliageCodecTests
{
    static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name);

    [Fact]
    public void FoliageStorageAndAuthoredDigestsMatchNative()
    {
        if (Environment.GetEnvironmentVariable("KE_FOLIAGE_PRIVATE") is { } privatePath)
        {
            PrivateProof(privatePath);
            return;
        }
        var corpus = new MapFoliageCases(Fixture("foliage-recipes.tsv"));
        var groups = new StringBuilder("group\tplaces\taccepted\tsha256\n");
        var rows = new StringBuilder("case\tplace\tanswer\n");
        foreach (MapFoliageCases.Recipe recipe in corpus.Recipes)
        {
            foreach (bool stored in new[] { false, true })
            {
                string form = stored ? "stored" : "inline";
                if (recipe.Form != "both" && recipe.Form != form) continue;
                string name = recipe.Name + "/" + form;
                var all = new StringBuilder();
                int accepted = 0;
                for (uint seed = 0; seed < recipe.Places; seed++)
                {
                    string json = corpus.Make(recipe, seed, stored);
                    bool whole = recipe.Name is "valid" or "empty-set" or "inline-duplicate-stable";
                    string answer = Answer(json, stored, whole, recipe.Name == "section-limit");
                    if (answer.StartsWith('D')) accepted++;
                    string line = FormattableString.Invariant($"{seed}\t{answer}\n");
                    all.Append(line);
                    if (seed == 0 || (recipe.Name == "valid" && seed % 8 == 0))
                        rows.Append(name).Append('\t').Append(line);
                }
                groups.Append(FormattableString.Invariant($"{name}\t{recipe.Places}\t{accepted}\t{Hash(Encoding.UTF8.GetBytes(all.ToString()))}\n"));
            }
        }
        Compare("foliage-rows.tsv", rows.ToString());
        Compare("foliage-groups.tsv", groups.ToString());
    }

    static (MapFoliageSet Set, MapFoliageStorageIndex? Index) Read(JsonElement value, bool stored)
    {
        if (stored) return MapFoliageStorage.ReadManifest(value);
        if (value.ValueKind == JsonValueKind.Null)
            return (value.Deserialize<MapFoliageSet>()!, null);
        return (MapFoliageJson.Read(value), null);
    }

    static string Answer(string text, bool stored, bool whole, bool checkSection)
    {
        try
        {
            byte[] json = Encoding.UTF8.GetBytes(text);
            if (text.Contains("@BADUTF8@", StringComparison.Ordinal))
            {
                byte[] before = Encoding.UTF8.GetBytes(text[..text.IndexOf("@BADUTF8@", StringComparison.Ordinal)]);
                int tail = before.Length + "@BADUTF8@".Length;
                json = [..before, 0xc0, 0xaf, ..json.AsSpan(tail)];
            }
            using JsonDocument document = JsonDocument.Parse(json, JsonOptions);
            if (checkSection)
            {
                using var compact = new MemoryStream();
                using (var writer = new Utf8JsonWriter(compact)) document.RootElement.WriteTo(writer);
                using var normalized = JsonDocument.Parse(compact.GetBuffer().AsMemory(0, checked((int)compact.Length)));
                _ = MapFoliageJson.Read(normalized.RootElement, 31);
            }
            (MapFoliageSet set, MapFoliageStorageIndex? index) = Read(document.RootElement, stored);
            string row = "D|" + Storage(set, index) + "|" + Write(w => MapFoliageProjection.Write(w, set));
            if (!whole) return row;
            var root = new MapDocument { Id = "fixture", Bounds = new MapBounds { MaxX = 512, MaxZ = 512 }, Foliage = set };
            string manifest = MapDocumentHash.OfManifest(root);
            try { return row + "|" + manifest + "|" + MapSurfaceSemantics.RootDigest(root); }
            catch (MapDocumentException error) when (error.Reason == MapDocumentRefusal.IdentityDuplicate &&
                error.SubjectKind == "advertised foliage chunk")
            {
                return row + "|" + manifest + "|-";
            }
        }
        catch (MapDocumentException error)
        {
            error = error.FieldPath is not null ? error : WithBlockPath(error);
            return MapRootReference.Refused(error, foliage: true);
        }
        catch (MapFoliageJsonException error)
        {
            return MapRootReference.Refused(error.ToDocument(null, "", null, null, null), foliage: true);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return MapRootReference.Refused(new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ""));
        }
    }

    static MapDocumentException WithBlockPath(MapDocumentException error) => new(error.Reason!.Value, error.Message)
    {
        FieldPath = "$.foliage",
        ActualHash = error.ActualHash,
        ActualNumber = error.ActualNumber,
        ActualInteger = error.ActualInteger,
        MinimumInteger = error.MinimumInteger,
        MaximumInteger = error.MaximumInteger,
        ActualCount = error.ActualCount,
        ActualByteCount = error.ActualByteCount,
        ExpectedByteCount = error.ExpectedByteCount,
        Limit = error.Limit,
        Budget = error.Budget,
        LayerId = error.LayerId,
        FoliageChunk = error.FoliageChunk,
        SubjectKind = error.SubjectKind,
    };

    static string Storage(MapFoliageSet set, MapFoliageStorageIndex? index) => index is null
        ? Write(w => MapFoliageJson.Write(w, set))
        : Write(w => MapFoliageStorage.WriteManifest(w, set, index));

    static string Write(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return Hash(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length)));
    }

    static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    static void Compare(string name, string actual)
    {
        if (Environment.GetEnvironmentVariable("KE_FOLIAGE_MANAGED_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, name), actual);
        else
            Assert.Equal(File.ReadLines(Fixture(name)), actual.Split('\n').SkipLast(1));
    }

    static void PrivateProof(string path)
    {
        bool stored = Environment.GetEnvironmentVariable("KE_FOLIAGE_PRIVATE_STORED") is not null;
        long started = Stopwatch.GetTimestamp();
        using var input = File.OpenRead(path);
        using var document = JsonDocument.Parse(input, JsonOptions);
        (MapFoliageSet set, MapFoliageStorageIndex? index) = Read(document.RootElement.GetProperty("foliage"), stored);
        if (Environment.GetEnvironmentVariable("KE_FOLIAGE_PRIVATE_REBUILD_INLINE") is { } inline)
        {
            MapFoliageSet complete = MapFoliageStorage.ReadComplete(set, index, Path.GetDirectoryName(path)!)!;
            using var outputStream = File.Create(inline);
            using var writer = new Utf8JsonWriter(outputStream);
            writer.WriteStartObject();
            writer.WritePropertyName("foliage");
            MapFoliageJson.Write(writer, complete);
            writer.WriteEndObject();
        }
        string storage = Storage(set, index);
        string authored = Write(w => MapFoliageProjection.Write(w, set));
        string output = Environment.GetEnvironmentVariable("KE_FOLIAGE_PRIVATE_OUTPUT")!;
        File.WriteAllText(output, FormattableString.Invariant($"{storage}\n{authored}\n{Stopwatch.GetElapsedTime(started).TotalSeconds}\n"));
    }
}
