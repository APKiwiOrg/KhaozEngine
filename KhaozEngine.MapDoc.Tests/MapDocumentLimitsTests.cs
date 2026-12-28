using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class MapDocumentLimitsTests
{
    [Fact]
    public void OneFileMap_LoadsUpToItsByteLimit()
    {
        // The name has two bytes for its first letter, so the limit counts bytes and not letters.
        string text = NativeFixtures.AnalyticV3Json().Replace("\"legacy\"", "\"legacy\", \"displayName\": \"\u00dcber\"");
        long bytes = Encoding.UTF8.GetByteCount(text);
        Assert.Equal("\u00dcber", MapDocumentFile.LoadText(text, Reads(root: bytes)).DisplayName);
        AssertRefused(() => MapDocumentFile.LoadText(text, Reads(root: bytes - 1), "map"), "MaxRootBytes", bytes, bytes - 1, source: "map");

        using var folder = new Folder();
        string path = Path.Combine(folder.Root, "one.json");
        File.WriteAllText(path, text);
        Assert.Equal("\u00dcber", MapDocumentFile.Load(path, Reads(root: bytes)).DisplayName);
        AssertRefused(() => MapDocumentFile.Load(path, Reads(root: bytes - 1)), "MaxRootBytes", bytes, bytes - 1, source: path);
    }

    [Theory]
    [InlineData("one file")]
    [InlineData("map.json")]
    [InlineData("tile")]
    public void ShippedByteLimit_RefusesAFileByItsLength(string kind)
    {
        using var folder = new Folder();
        MapDocument doc = Document(1);
        string tiled = Path.Combine(folder.Root, "tiled"), one = Path.Combine(folder.Root, "one.json");
        MapDocumentFile.SaveTiled(doc, tiled);
        MapDocumentFile.Save(doc, one);
        string file = kind switch { "one file" => one, "map.json" => Path.Combine(tiled, "map.json"), _ => TileFiles(tiled).Single() };
        long limit = kind == "tile" ? MapDocumentLimits.MaxTileBytes : MapDocumentLimits.MaxRootBytes;
        using (FileStream stream = File.OpenWrite(file)) stream.SetLength(limit + 1);
        AssertRefused(() => MapDocumentFile.Load(kind == "one file" ? one : tiled), kind == "tile" ? "MaxTileBytes" : "MaxRootBytes",
            limit + 1, limit, source: kind == "tile" ? tiled : file, path: file);
    }

    [Fact]
    public void OneFileSave_RefusesBeforeTheFirstByte()
    {
        using var folder = new Folder();
        string path = Path.Combine(folder.Root, "one.json");
        MapDocument doc = Document(3);
        MapDocumentFile.Save(doc, path);
        byte[] saved = File.ReadAllBytes(path);
        Assert.Equal(MapDocumentFile.SaveText(doc), Encoding.UTF8.GetString(saved));
        MapDocumentFile.SaveWithin(Limits(root: saved.Length), doc, path);
        Assert.Equal(saved, File.ReadAllBytes(path));

        MapFileLimits smaller = Limits(root: saved.Length - 1);
        using var stream = new MemoryStream();
        AssertRefused(() => MapDocumentFile.SaveWithin(smaller, doc, path), "MaxRootBytes", saved.Length, saved.Length - 1);
        AssertRefused(() => MapDocumentFile.SaveToWithin(smaller, doc, stream), "MaxRootBytes", saved.Length, saved.Length - 1);
        Assert.Equal(saved, File.ReadAllBytes(path));
        Assert.Equal(0, stream.Length);
    }

    /// <summary>A save counts as a load does, through every piece of the text and past each mark inside a string.</summary>
    [Fact]
    public void OneFileSave_CountsObjectsAndListsAsALoadDoes()
    {
        using var folder = new Folder();
        string path = Path.Combine(folder.Root, "one.json");
        MapDocument doc = Document(3_000);
        doc.DisplayName = string.Concat(Enumerable.Repeat("[{\\\"/", 20_000));
        MapDocumentFile.Save(doc, path);
        byte[] saved = File.ReadAllBytes(path);
        int count = Containers(path);
        Assert.InRange(count, 3_000, 10_000);

        MapDocumentFile.SaveWithin(Limits(containers: count), doc, path);
        Assert.Equal(3_000, MapDocumentFile.Load(path, Reads(containers: count)).Placements.Count);
        MapFileLimits smaller = Limits(containers: count - 1);
        AssertRefused(() => MapDocumentFile.SaveWithin(smaller, doc, path), "MaxRootContainers", count, count - 1);
        AssertRefused(() => MapDocumentFile.Load(path, new MapDocumentLoadOptions { Limits = smaller }), "MaxRootContainers", count, count - 1, source: path);
        Assert.Equal(saved, File.ReadAllBytes(path));
    }

    /// <summary>The count is taken from the whole text before a member is looked at, so a name that stands twice comes after it.</summary>
    [Theory]
    [InlineData("one file")]
    [InlineData("map.json")]
    public void RootContainers_AreCountedBeforeAMemberIsLookedAt(string kind)
    {
        const string json = """
            {
              // A comment [ with { marks
              "id": "[{\\\"[{", "ID": 1, /* and [ another / { one */
              "regions": [[], [{}], {"[": [1, 2], "text": "\\\\"}]
            }
            """;
        using var folder = new Folder();
        string path = Path.Combine(folder.Root, "map.json");
        File.WriteAllText(path, json);
        string target = kind == "map.json" ? folder.Root : path;
        AssertRefused(() => MapDocumentFile.Load(target, Reads(containers: 6)), "MaxRootContainers", 7, 6, source: path, path: path);
        Assert.Equal(MapDocumentRefusal.SchemaMemberDuplicate,
            Assert.Throws<MapDocumentException>(() => MapDocumentFile.Load(target, Reads(containers: 7))).Reason);
    }

    /// <summary>A map of an older format version is copied to be converted, so it has a smaller byte limit of its own.</summary>
    [Fact]
    public void OlderFormatVersion_HasASmallerByteLimit()
    {
        string old = NativeFixtures.AnalyticV3Json();
        long bytes = Encoding.UTF8.GetByteCount(old);
        MapDocument converted = MapDocumentFile.LoadText(old, Reads(converted: bytes));
        var error = AssertRefused(() => MapDocumentFile.LoadText(old, Reads(converted: bytes - 1), "map"), "MaxConvertedRootBytes", bytes, bytes - 1, source: "map");
        Assert.Equal(3, error.ActualVersion);
        Assert.Equal(converted.Id, MapDocumentFile.LoadText(MapDocumentFile.SaveText(converted), Reads(converted: 1)).Id);
        // Without a step nothing is copied, so the missing step is the refusal.
        MapDocumentLoadOptions none = Reads(converted: 1);
        none.Migrations.Clear();
        Assert.Equal(MapDocumentRefusal.DocumentMigrationMissing, Assert.Throws<MapDocumentException>(() => MapDocumentFile.LoadText(old, none)).Reason);
    }

    [Fact]
    public void HalfASurrogatePair_InAnOlderMapIsMalformed()
    {
        string old = NativeFixtures.AnalyticV3Json().Replace("\"legacy\"", "\"legacy\", \"displayName\": \"\\ud800\"");
        Assert.Equal(MapDocumentRefusal.SchemaMalformed, Assert.Throws<MapDocumentException>(() => MapDocumentFile.LoadText(old)).Reason);
    }

    /// <summary>Each limit of a tiled map holds in both directions, and a refused save leaves every file.</summary>
    [Theory]
    [InlineData("MaxRootBytes")]
    [InlineData("MaxRootContainers")]
    [InlineData("MaxTileBytes")]
    [InlineData("MaxTileRows")]
    public void TiledMap_SavesAndLoadsUpToEachLimit(string budget)
    {
        using var folder = new Folder();
        string reference = Path.Combine(folder.Root, "reference"), target = Path.Combine(folder.Root, "target");
        MapDocument larger = Document(5);
        MapDocumentFile.SaveTiled(larger, reference);
        long actual = budget switch
        {
            "MaxRootBytes" => new FileInfo(Path.Combine(reference, "map.json")).Length,
            "MaxRootContainers" => Containers(Path.Combine(reference, "map.json")),
            "MaxTileBytes" => TileFiles(reference).Max(file => new FileInfo(file).Length),
            _ => 5
        };
        bool root = budget.StartsWith("MaxRoot", StringComparison.Ordinal);
        MapFileLimits enough = Of(actual), small = Of(actual - 1);

        MapDocumentFile.SaveTiled(Document(1), target);
        MapDocument doc = MapDocumentFile.LoadTiled(target);
        doc.Placements.Clear();
        doc.Placements.AddRange(larger.Placements);
        var before = AssertFixtures.Files(target);
        MapDocumentException error = AssertRefused(() => MapDocumentFile.SaveTiled(doc, target, null, new MapDocumentSaveOptions { Limits = small }),
            budget, actual, actual - 1);
        Assert.Equal(root ? null : new MapTileCoord(0, 0), error.Tile);
        Assert.Equal(before, AssertFixtures.Files(target));

        MapDocumentFile.SaveTiled(doc, target, null, new MapDocumentSaveOptions { Limits = enough });
        Assert.Equal(5, MapDocumentFile.LoadTiled(target, new MapDocumentLoadOptions { Limits = enough }).Placements.Count);
        error = AssertRefused(() => MapDocumentFile.LoadTiled(target, new MapDocumentLoadOptions { Limits = small }), budget, actual, actual - 1);
        Assert.Equal(root ? Path.Combine(target, "map.json") : target, error.SourceName);
        Assert.Equal(root ? null : new MapTileCoord(0, 0), error.Tile);

        MapFileLimits Of(long limit) => budget switch
        {
            "MaxRootBytes" => Limits(root: limit),
            "MaxRootContainers" => Limits(containers: (int)limit),
            "MaxTileBytes" => Limits(tile: limit),
            _ => Limits(rows: (int)limit)
        };
    }

    [Fact]
    public void TileRows_CountEveryListBeforeAnythingIsReadFromOne()
    {
        // Neither the doubled list nor the row without an id is looked at first.
        const string json = """{"placements":[{},{}],"Placements":[{}],"spawns":[{}],"playerSpawns":[{}],"sculpt":[{}],"tags":[1,2]}""";
        var tile = new MapTileCoord(2, -3);
        var error = AssertRefused(() => MapTileFile.Parse(json, "map", tile, "hash", MapDocRegistry.CreateDefault(), Limits(rows: 5)),
            "MaxTileRows", 6, 5, source: "map");
        Assert.Equal(tile, error.Tile);
        Assert.NotEqual(MapDocumentRefusal.WorkCapacityExceeded, Assert.Throws<MapDocumentException>(
            () => MapTileFile.Parse(json, "map", tile, "hash", MapDocRegistry.CreateDefault(), Limits(rows: 6))).Reason);
    }

    /// <summary>A long list of plain values must not get an object for each value, whatever stands in the list or beside it.</summary>
    [Theory]
    [InlineData("numbers", "0", "")]
    [InlineData("numbers and a list", "0", ",[]")]
    [InlineData("texts", "\"\"", "")]
    [InlineData("texts in a one-file map", "\"\"", "")]
    public void LongList_TakesMemoryByItsSize(string list, string value, string end)
    {
        string values = string.Join(',', Enumerable.Repeat(value, (1 << 20) / (value.Length + 1))) + end;
        string json = list switch
        {
            "texts" => $$"""{"placements":[{"id":"a","kind":"b","x":0,"z":0,"tags":[{{values}}]}]}""",
            "texts in a one-file map" => $$"""{"formatVersion":9,"id":"m","terrain":{},"placements":[{"id":"a","kind":"b","x":0,"z":0,"tags":[{{values}}]}]}""",
            _ => $$"""{"sculpt":[{"tileX":0,"tileZ":0,"deltas":[{{values}}]}]}"""
        };
        long before = GC.GetAllocatedBytesForCurrentThread();
        Exception? refusal = Record.Exception(() =>
        {
            if (list == "texts in a one-file map") MapDocumentFile.LoadText(json);
            else MapTileFile.Parse(json, "map", default, "hash", MapDocRegistry.CreateDefault());
        });
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(refusal is null or MapDocumentException, refusal?.ToString());
        Assert.True(bytes < 60L * json.Length, $"{bytes / json.Length} bytes for each byte of the file");
    }

    [Fact]
    public void RepeatedName_BehindPlainValuesIsRefusedAtItsObject()
    {
        const string json = """{"sculpt":[{"tileX":0,"tileZ":0,"deltas":[0,1,[],{"a":1,"b":{"c":1,"C":2},"A":2}]}]}""";
        var error = Assert.Throws<MapDocumentException>(() => MapTileFile.Parse(json, "map", default, "hash", MapDocRegistry.CreateDefault()));
        Assert.Equal(MapDocumentRefusal.SchemaMemberDuplicate, error.Reason);
        Assert.Equal("$.sculpt[0].deltas[3]", error.FieldPath);
        error = Assert.Throws<MapDocumentException>(() => MapTileFile.Parse(json.Replace(",\"A\":2", ""), "map", default, "hash", MapDocRegistry.CreateDefault()));
        Assert.Equal(MapDocumentRefusal.SchemaMemberDuplicate, error.Reason);
        Assert.Equal("$.sculpt[0].deltas[3].b", error.FieldPath);
    }

    static MapDocument Document(int placements)
    {
        MapDocument doc = MapDocumentFile.LoadText(NativeFixtures.AnalyticV3Json());
        doc.Placements.Clear();
        for (int i = 0; i < placements; i++)
            doc.Placements.Add(new MapPlacement { Id = $"tree-{i}", Kind = "tree", X = 1 + i, Z = 2 });
        return doc;
    }

    static MapDocumentException AssertRefused(Action action, string budget, long actual, long limit, string? source = null, string? path = null)
    {
        var error = Assert.Throws<MapDocumentException>(action);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal(budget, error.Budget);
        Assert.Equal(actual, budget is "MaxTileRows" or "MaxRootContainers" ? error.ActualCount : error.ActualByteCount);
        Assert.Equal(limit, error.Limit);
        if (source is not null) Assert.Equal(source, error.SourceName);
        if (path is not null) Assert.Equal(path, error.Path);
        return error;
    }

    static int Containers(string file)
    {
        using JsonDocument read = JsonDocument.Parse(File.ReadAllBytes(file));
        return Of(read.RootElement);

        static int Of(JsonElement node) => node.ValueKind switch
        {
            JsonValueKind.Object => 1 + node.EnumerateObject().Sum(member => Of(member.Value)),
            JsonValueKind.Array => 1 + node.EnumerateArray().Sum(Of),
            _ => 0
        };
    }

    static string[] TileFiles(string directory) =>
        Directory.GetFiles(Path.Combine(directory, "tiles"), "t_*.json", SearchOption.AllDirectories);

    static MapDocumentLoadOptions Reads(long? root = null, long? converted = null, int? containers = null) =>
        new() { Limits = Limits(root, converted: converted, containers: containers) };

    static MapFileLimits Limits(long? root = null, long? tile = null, int? rows = null, long? converted = null, int? containers = null)
    {
        MapFileLimits shipped = MapFileLimits.Shipped;
        return new(root ?? shipped.RootBytes, converted ?? shipped.ConvertedRootBytes, containers ?? shipped.RootContainers,
            tile ?? shipped.TileBytes, rows ?? shipped.TileRows);
    }

    sealed class Folder : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("khaoz-map-limits-").FullName;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
