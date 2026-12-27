using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliageCodecTests
{
    static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly MapDocumentLoadOptions LoadOptions = new();
    static readonly JsonSerializerOptions RootSerializer = MapDocumentFile.CreateOptions(LoadOptions.Registry, write: false);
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
                foreach (bool throughRoot in new[] { false, true })
                {
                    if (throughRoot && recipe.Name.StartsWith("section-limit", StringComparison.Ordinal)) continue;
                    string name = recipe.Name + "/" + form + (throughRoot ? "/root" : "/direct");
                    var all = new StringBuilder();
                    int accepted = 0;
                    for (uint seed = 0; seed < recipe.Places; seed++)
                    {
                        string json = corpus.Make(recipe, seed, stored);
                        byte[] bytes = Bytes(json);
                        int? ceiling = recipe.Name == "section-limit" ? 31 : recipe.Name == "section-limit-exact" ? 32 : null;
                        string answer = throughRoot ? RootAnswer(WholeRoot(bytes, stored), stored) : DirectAnswer(bytes, stored, ceiling);
                        if (answer.StartsWith('D')) accepted++;
                        string line = FormattableString.Invariant($"{seed}\t{answer}\n");
                        all.Append(line);
                        if (seed == 0 || (recipe.Name == "valid" && seed % 8 == 0))
                            rows.Append(name).Append('\t').Append(line);
                    }
                    groups.Append(FormattableString.Invariant($"{name}\t{recipe.Places}\t{accepted}\t{Hash(Encoding.UTF8.GetBytes(all.ToString()))}\n"));
                }
            }
        }
        Compare("foliage-rows.tsv", rows.ToString());
        Compare("foliage-groups.tsv", groups.ToString());
        if (Environment.GetEnvironmentVariable("KE_FOLIAGE_PLACES") is { } path && Places is not null)
            File.WriteAllLines(path, Places.OrderByDescending(row => row.Value)
                .Select(row => FormattableString.Invariant($"{row.Value}\t{row.Key}")));
    }

    [Fact]
    public void SeededFoliageRootsMatchNative()
    {
        if (Environment.GetEnvironmentVariable("KE_FOLIAGE_PRIVATE") is not null) return;
        var groups = new StringBuilder("group\tplaces\taccepted\tsha256\n");
        var rows = new StringBuilder("case\tplace\tanswer\n");
        using var full = Environment.GetEnvironmentVariable("KE_FOLIAGE_FULL_TRACE") is { } path ? File.CreateText(path) : null;
        foreach (bool stored in new[] { false, true })
        {
            string form = stored ? "stored" : "inline";
            Run("valid", 0, 1000, 0, -1);
            string[] byteNames = ["flip", "remove", "move", "repeat", "cut"];
            for (int edits = 1; edits <= 3; ++edits)
            {
                uint ordinal = (uint)(edits - 1);
                Run(FormattableString.Invariant($"member-{edits}"), 20_000 + ordinal * 2000, edits == 1 ? 1334U : 1333U, edits, -1);
                for (int kind = 0; kind < byteNames.Length; ++kind)
                {
                    uint group = ordinal * 5 + (uint)kind;
                    Run(FormattableString.Invariant($"{byteNames[kind]}-{edits}"), 40_000 + group * 200, group < 5 ? 134U : 133U, edits, kind);
                }
            }

            void Run(string kind, uint start, uint count, int edits, int byteKind)
            {
                string name = form + "/" + kind;
                var all = new StringBuilder();
                uint accepted = 0;
                for (uint index = 0; index < count; ++index)
                {
                    uint seed = start + index;
                    JsonTree tree = MapFoliageRich.Make(seed, stored);
                    var roll = new Dice(seed + 0x72b9c5a7U);
                    if (byteKind < 0)
                        for (int edit = 0; edit < edits; ++edit)
                            MapJsonDamage.Member(tree, roll, "layers");
                    byte[] bytes = tree.Serialize();
                    if (byteKind >= 0)
                        for (int edit = 0; edit < edits; ++edit)
                            bytes = MapJsonDamage.Bytes(bytes, roll, byteKind);
                    string answer = RootAnswer(WholeRoot(bytes, stored), stored);
                    if (answer.StartsWith('D')) accepted++;
                    string line = FormattableString.Invariant($"{seed}\t{answer}\n");
                    all.Append(line);
                    if (index % 31 == 0) rows.Append(name).Append('\t').Append(line);
                    if (full is not null) full.Write(name + "\t" + line);
                }
                if (edits == 0) Assert.Equal(count, accepted);
                groups.Append(FormattableString.Invariant($"{name}\t{count}\t{accepted}\t{Hash(Encoding.UTF8.GetBytes(all.ToString()))}\n"));
            }
        }
        Compare("foliage-rich-rows.tsv", rows.ToString());
        Compare("foliage-rich-groups.tsv", groups.ToString());
    }

    [Fact]
    public void ProductionSectionByteCeilingAdmitsItsExactSize()
    {
        if (Environment.GetEnvironmentVariable("KE_FOLIAGE_PRIVATE") is not null) return;
        const int limit = (int)MapFoliagePayloadLimits.MaxUtf8Bytes;
        var bytes = new byte[limit + 1];
        System.Array.Fill(bytes, (byte)'a');
        "{\"payloadVersion\":1,\"layers\":[],\"padding\":\""u8.CopyTo(bytes);
        foreach (int extra in new[] { 0, 1 })
        {
            int length = limit + extra;
            bytes[length - 2] = (byte)'"';
            bytes[length - 1] = (byte)'}';
            using JsonDocument json = JsonDocument.Parse(bytes.AsMemory(0, length));
            var error = Assert.Throws<MapDocumentException>(() => MapFoliageJson.Read(json.RootElement));
            bytes[length - 2] = (byte)'a';
            bytes[length - 1] = (byte)'a';
            if (extra == 0) Assert.Equal(MapDocumentRefusal.SchemaMemberUnknown, error.Reason);
            else
            {
                Assert.Equal(MapDocumentRefusal.FoliageSectionByteLimitExceeded, error.Reason);
                Assert.Equal(length, error.ActualByteCount);
                Assert.Equal(limit, error.Limit);
            }
        }
    }

    static (MapFoliageSet Set, MapFoliageStorageIndex? Index) Read(JsonElement value, bool stored)
    {
        if (stored) return MapFoliageStorage.ReadManifest(value);
        if (value.ValueKind == JsonValueKind.Null)
            return (value.Deserialize<MapFoliageSet>()!, null);
        return (MapFoliageJson.Read(value), null);
    }

    static byte[] Bytes(string text)
    {
        byte[] json = Encoding.UTF8.GetBytes(text);
        const string marker = "@BADUTF8@";
        int position = text.IndexOf(marker, StringComparison.Ordinal);
        if (position < 0) return json;
        int offset = Encoding.UTF8.GetByteCount(text.AsSpan(0, position));
        return [..json.AsSpan(0, offset), 0xc0, 0xaf, ..json.AsSpan(offset + marker.Length)];
    }

    static byte[] WholeRoot(byte[] block, bool stored) =>
        [.."""{"formatVersion":9,"id":"fixture","bounds":{"minX":0,"minZ":0,"maxX":512,"maxZ":512},"terrain":{},"""u8,
         ..(stored ? "\"schemeVersion\":1,\"tiles\":[],"u8 : ReadOnlySpan<byte>.Empty),
         .."\"foliage\":"u8, ..block, (byte)'}'];

    static string BlockHashes(MapFoliageSet? set, MapFoliageStorageIndex? index) =>
        set is null ? "-|-" : Storage(set, index) + "|" + Write(w => MapFoliageProjection.Write(w, set));

    static string RootAnswer(byte[] bytes, bool stored)
    {
        try
        {
            MapDocument document;
            MapFoliageStorageIndex? index = null;
            if (stored)
            {
                MapTiledFile.ManifestContents result = MapTiledFile.ReadManifestContents(bytes, LoadOptions, "fixture", RootSerializer);
                document = result.Document;
                index = result.Foliage;
            }
            else document = MapDocumentFile.ReadTextContents(MapRootReference.Text(bytes), LoadOptions, "fixture", RootSerializer);

            string prefix = "D|" + BlockHashes(document.Foliage, index) + "|" + MapRootReference.ManifestDigest(document) + "|";
            try { return prefix + MapRootReference.NativeDigest(document); }
            catch (MapDocumentException error) when (error.Reason == MapDocumentRefusal.IdentityDuplicate &&
                error.SubjectKind == "advertised foliage chunk")
            {
                return prefix + "-";
            }
        }
        catch (MapDocumentException error) { return Refused(error); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return Refused(error, new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ""));
        }
    }

    static string DirectAnswer(byte[] json, bool stored, int? sectionCeiling)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, JsonOptions);
            if (sectionCeiling is int limit)
            {
                using var compact = new MemoryStream();
                using (var writer = new Utf8JsonWriter(compact)) document.RootElement.WriteTo(writer);
                using var normalized = JsonDocument.Parse(compact.GetBuffer().AsMemory(0, checked((int)compact.Length)));
                return "D|" + BlockHashes(MapFoliageJson.Read(normalized.RootElement, limit), null);
            }
            (MapFoliageSet set, MapFoliageStorageIndex? index) = Read(document.RootElement, stored);
            return "D|" + BlockHashes(set, index);
        }
        catch (MapDocumentException error) { return Refused(error); }
        catch (MapFoliageJsonException error)
        {
            return Refused(error, error.ToDocument(null, "", null, null, null));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return Refused(error, new MapDocumentException(MapDocumentRefusal.SchemaMalformed, ""));
        }
    }

    static readonly Dictionary<string, int>? Places =
        Environment.GetEnvironmentVariable("KE_FOLIAGE_PLACES") is not null ? new(StringComparer.Ordinal) : null;

    static string Refused(Exception source, MapDocumentException? answer = null)
    {
        MapRootReference.Count(source, Places);
        return MapRootReference.Refused(answer ?? (MapDocumentException)source, foliage: true);
    }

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
