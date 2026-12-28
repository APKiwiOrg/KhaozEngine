using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapCompleteExpansionTraceTests
{
    static readonly string[] Scenes = ["cave", "river", "rooms", "shore", "stacked"];

    [Fact]
    public void Complete_expansion_matches_native_trace()
    {
        var trace = new StringBuilder();
        foreach (string scene in Scenes)
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, scene);
            string tiled = Path.Combine(folder, "tiled");
            var whole = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapScenesStorage.ReadAssets(folder, whole);
            Add("whole", whole);
            using (var pinned = MapDocumentSource.OpenTiled(tiled, MapScenesStorage.Verify()))
                Add("tiled", pinned.Manifest);
            Add("tiled-resident", MapDocumentFile.LoadTiled(tiled, MapScenesStorage.Verify()));

            void Add(string form, MapDocument document)
            {
                trace.Append(scene).Append('\t').Append(form).Append('\t');
                try
                {
                    var result = MapPrefabResolver.Expand(document, assets);
                    trace.AppendJoin('\t', result.Digest, result.AnnotationDigest, result.ClosureHash, result.SourceFingerprint ?? "-");
                }
                catch (MapDocumentException error)
                {
                    trace.AppendJoin('\t', "E", ((int?)error.Reason)?.ToString(CultureInfo.InvariantCulture),
                        error.DocumentId, error.Operation);
                }
                trace.Append('\n');
            }
        }
        Compare("complete-expansion.tsv", trace);
    }

    [Fact]
    public void Complete_expansion_refusal_order_matches_native_trace()
    {
        var trace = new StringBuilder();
        Add("preflight-before-ownership", "rooms", node => node.Remove("resolverIdentity"), limited: true);
        Add("ownership", "rooms", node => node.Remove("resolverIdentity"));
        Add("numeric-before-product", "cave", node =>
        {
            node["numericIdHighWaterMark"] = "0";
            node["placements"]![0]!["x"] = 2_000_000;
        });
        Add("numeric", "cave", node => node["numericIdHighWaterMark"] = "0");
        Add("product", "cave", node => node["placements"]![0]!["x"] = 2_000_000);
        Add("product-before-foliage", "shore", node =>
        {
            node["placements"]![0]!["x"] = 2_000_000;
            node["foliage"]!["layers"]![0]!["support"]!["surfaceId"] = "absent";
        });
        Add("foliage", "shore", node => node["foliage"]!["layers"]![0]!["support"]!["surfaceId"] = "absent");
        Compare("complete-expansion-refusals.tsv", trace);

        void Add(string label, string scene, Action<JsonObject> change, bool limited = false)
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, scene);
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "whole.json")))!.AsObject();
            change(root);
            string json = root.ToJsonString();
            var document = MapDocumentFile.ReadTextContents(json, MapScenesStorage.Verify(), "expansion trace");
            var assets = MapScenesStorage.ReadAssets(folder, document);
            var limits = limited ? new MapPrefabExpansionLimits(MaxPayloadBytes: 0) : new MapPrefabExpansionLimits();
            var error = Assert.ThrowsAny<MapDocumentException>(
                () => MapPrefabResolver.ExpandWithLimits(document, assets, new MapQueryLimits(), limits));
            trace.AppendJoin('\t', label, scene, json, ((int?)error.Reason)?.ToString(CultureInfo.InvariantCulture),
                error.FieldPath, error.Budget, error.ActualCount?.ToString(CultureInfo.InvariantCulture),
                error.Limit?.ToString(CultureInfo.InvariantCulture), error.PlacementId, error.LayerId, error.SurfaceId ?? "-");
            trace.Append('\n');
        }
    }

    [Fact]
    public void Source_fingerprint_uses_live_tiles_in_coordinate_order()
    {
        const string occupied = """{"placements":[],"spawns":[],"playerSpawns":[{"id":"north-start","x":1,"z":-31,"yaw":0,"enabled":true,"tags":[]}],"sculpt":[]}""";
        const string empty = """{"placements":[],"spawns":[],"playerSpawns":[],"sculpt":[]}""";
        string folder = Path.Combine(MapScenesStorage.Fixtures, "shore");
        var original = MapSurfaceSessionFolder.Snapshot(Path.Combine(folder, "tiled"));
        string scratch = Directory.CreateTempSubdirectory("expansion-occupied-tiles-").FullName;
        try
        {
            MapSurfaceSessionFolder.Restore(scratch, original);
            string path = Path.Combine(scratch, "map.json");
            var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var baseTile = manifest["tiles"]!.AsArray().Single()!;
            var options = MapScenesStorage.Verify();
            var assets = MapScenesStorage.ReadAssets(folder, MapDocumentFile.Load(Path.Combine(folder, "whole.json")));
            var extraTile = Tile(new(0, -2), occupied);
            var emptyTile = Tile(new(0, 1), empty);
            manifest["tiles"] = new JsonArray(extraTile, baseTile.DeepClone());
            File.WriteAllText(path, manifest.ToJsonString());
            var ordered = MapPrefabResolver.Expand(MapDocumentFile.LoadTiled(scratch, options), assets);
            Assert.NotNull(ordered.SourceFingerprint);
            manifest["tiles"] = new JsonArray(baseTile.DeepClone(), extraTile.DeepClone());
            File.WriteAllText(path, manifest.ToJsonString());
            var reordered = MapDocumentFile.LoadTiled(scratch, options);
            Assert.Equal(new[] { -2, 0 }, reordered.Tiles!.Entries.Select(entry => entry.Coord.Z));
            Assert.Equal(ordered.SourceFingerprint, MapPrefabResolver.Expand(reordered, assets).SourceFingerprint);
            manifest["tiles"] = new JsonArray(extraTile.DeepClone(), baseTile.DeepClone(), emptyTile);
            File.WriteAllText(path, manifest.ToJsonString());
            var loaded = MapDocumentFile.LoadTiled(scratch, options);
            Assert.Equal(new[] { -2, 0, 1 }, loaded.Tiles!.Entries.Select(entry => entry.Coord.Z));
            Assert.Equal(ordered.SourceFingerprint, MapPrefabResolver.Expand(loaded, assets).SourceFingerprint);

            JsonObject Tile(MapTileCoord coordinate, string body)
            {
                var content = MapTileFile.Parse(body, scratch, coordinate, new string('0', 64), options.Registry);
                string hash = MapDocumentHash.OfLists(content.Lists, options.Registry);
                Directory.CreateDirectory(MapTileFile.ShardPath(scratch, coordinate));
                File.WriteAllText(MapTileFile.PathOf(scratch, coordinate, hash), body);
                return new() { ["x"] = coordinate.X, ["z"] = coordinate.Z, ["hash"] = hash };
            }
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    static void Compare(string fixture, StringBuilder trace)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_COMPLETE_EXPANSION_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, fixture), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(fixture)).ReplaceLineEndings("\n"), trace.ToString());
    }
}
