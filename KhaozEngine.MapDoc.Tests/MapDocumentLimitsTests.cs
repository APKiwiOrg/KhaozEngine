using System;
using System.IO;
using System.Linq;
using System.Text;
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

    /// <summary>Each limit of a tiled map holds in both directions, and a refused save leaves every file.</summary>
    [Theory]
    [InlineData("MaxRootBytes")]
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
            "MaxTileBytes" => TileFiles(reference).Max(file => new FileInfo(file).Length),
            _ => 5
        };
        MapFileLimits enough = Of(actual), small = Of(actual - 1);

        MapDocumentFile.SaveTiled(Document(1), target);
        MapDocument doc = MapDocumentFile.LoadTiled(target);
        doc.Placements.Clear();
        doc.Placements.AddRange(larger.Placements);
        var before = AssertFixtures.Files(target);
        MapDocumentException error = AssertRefused(() => MapDocumentFile.SaveTiled(doc, target, null, new MapDocumentSaveOptions { Limits = small }),
            budget, actual, actual - 1);
        Assert.Equal(budget == "MaxRootBytes" ? null : new MapTileCoord(0, 0), error.Tile);
        Assert.Equal(before, AssertFixtures.Files(target));

        MapDocumentFile.SaveTiled(doc, target, null, new MapDocumentSaveOptions { Limits = enough });
        Assert.Equal(5, MapDocumentFile.LoadTiled(target, new MapDocumentLoadOptions { Limits = enough }).Placements.Count);
        error = AssertRefused(() => MapDocumentFile.LoadTiled(target, new MapDocumentLoadOptions { Limits = small }), budget, actual, actual - 1);
        Assert.Equal(budget == "MaxRootBytes" ? Path.Combine(target, "map.json") : target, error.SourceName);
        Assert.Equal(budget == "MaxRootBytes" ? null : new MapTileCoord(0, 0), error.Tile);

        MapFileLimits Of(long limit) => budget switch
        {
            "MaxRootBytes" => Limits(root: limit),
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
        Assert.Equal(actual, budget == "MaxTileRows" ? error.ActualCount : error.ActualByteCount);
        Assert.Equal(limit, error.Limit);
        if (source is not null) Assert.Equal(source, error.SourceName);
        if (path is not null) Assert.Equal(path, error.Path);
        return error;
    }

    static string[] TileFiles(string directory) =>
        Directory.GetFiles(Path.Combine(directory, "tiles"), "t_*.json", SearchOption.AllDirectories);

    static MapDocumentLoadOptions Reads(long root) => new() { Limits = Limits(root: root) };

    static MapFileLimits Limits(long? root = null, long? tile = null, int? rows = null) => new(
        root ?? MapDocumentLimits.MaxRootBytes, tile ?? MapDocumentLimits.MaxTileBytes, rows ?? MapDocumentLimits.MaxTileRows);

    sealed class Folder : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("khaoz-map-limits-").FullName;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
