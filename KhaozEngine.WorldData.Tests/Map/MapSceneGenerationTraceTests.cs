using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneGenerationTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Published_generation_matches_in_both_storage_forms()
    {
        var output = new StringBuilder();
        string? directory = Environment.GetEnvironmentVariable("KE_MAP_SCENE_GENERATION_UPDATE");
        string groups = Path.Combine(directory ?? Fixture, "scene-roof-groups.json");
        if (directory is not null) File.WriteAllText(groups, RoofGroups());
        else Assert.Equal(File.ReadAllText(groups).ReplaceLineEndings("\n"), RoofGroups());
        // The map, its own building and a distant one name the door of roof-thrice a roof.
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked", "roof-thrice", "roof-groups" })
        foreach (string form in scene.StartsWith("roof-", StringComparison.Ordinal) ? new[] { "whole" } : ["whole", "tiled"])
        {
            string folder = Path.Combine(Fixture, "maps", scene == "roof-groups" ? "rooms" : scene);
            string file = scene switch { "roof-thrice" => Path.Combine(Fixture, "placement-cell-roof-thrice.json"), "roof-groups" => groups, _ => Path.Combine(folder, "whole.json") };
            using var source = form == "whole"
                ? MapDocumentSource.FromDocument(MapDocumentFile.ReadTextContents(
                    File.ReadAllText(file), new(), "scene generation"))
                : MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            var assets = MapAssetClosure.Load(source.Manifest.NativeAssets, scene == "roof-thrice" ? new MapScenesUnionAssets(Fixture) : new MapDirectoryAssetSource(folder));
            var result = MapSceneSource.Capture(source, assets);
            Append(output, scene, form, "default", 0, result);
            if (scene == "rooms" && form == "whole")
            {
                Assert.Equal(MapSceneSourceStatus.Ready, result.Status);
                long retained = result.Work.RetainedBytes;
                const long catalogueBytes = 192;
                long belowPeak = retained + catalogueBytes - 1;
                var tight = MapSceneSource.Capture(source, assets, new(MaxMetadataBytes: belowPeak));
                Assert.Equal(MapSceneSourceStatus.CapacityExceeded, tight.Status);
                var capacity = Assert.IsType<MapSceneCapacity>(tight.Capacity);
                Assert.Equal(nameof(MapSceneLimits.MaxMetadataBytes), capacity.LimitName);
                Assert.Equal((decimal)(retained + catalogueBytes), capacity.Requested);
                Assert.Equal(belowPeak, capacity.Allowance);
                Assert.Equal(0, tight.Work.RetainedBytes);
                var admitted = MapSceneSource.Capture(source, assets, new(MaxMetadataBytes: retained + catalogueBytes));
                Assert.Equal(MapSceneSourceStatus.Ready, admitted.Status);
                Assert.Equal(retained, admitted.Work.RetainedBytes);
                Append(output, scene, form, "bytes", retained + catalogueBytes, admitted);
            }
            if (result.Status != MapSceneSourceStatus.Ready || scene is not ("shore" or "roof-thrice"))
                continue;
            var limits = new MapSceneLimits();
            foreach (var (name, value, choose) in Limits(limits, result.Work, source.Tiles.Entries.Count))
            {
                Append(output, scene, form, name, value, MapSceneSource.Capture(source, assets, choose(value)));
                Append(output, scene, form, name, value - 1, MapSceneSource.Capture(source, assets, choose(value - 1)));
            }
        }
        if (directory is not null)
            File.WriteAllText(Path.Combine(directory, "scene-generation.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "scene-generation.tsv")).ReplaceLineEndings("\n"), output.ToString());
    }

    /// <summary>Two houses and four rooms of the map itself, in one group with a link, one of rooms in the houses, one of rooms in the map and one without a room.</summary>
    static string RoofGroups()
    {
        var document = MapDocumentFile.Load(Path.Combine(Fixture, "maps", "rooms", "whole.json"));
        var linked = FarRoomFixtures.Add(document, "east/roof", 14, 17, 20, 23);
        MapPrefabReference House(string room) => FarRoomFixtures.World(MapPrefabChildKind.Record, room);
        document.BuildingIntent = new(1, linked.RoofLinks,
        [
            new("halls", [FarRoomFixtures.Room(14), FarRoomFixtures.Room(17)]), new("house-rooms", [House("east/lower"), House("west/lower")]),
            new("open-halls", [FarRoomFixtures.Room(20), FarRoomFixtures.Room(23)]), new("without-rooms", []),
        ], [], []) { Roofs = linked.Roofs, Storeys = linked.Storeys };
        return MapDocumentFile.SaveText(document);
    }

    static IEnumerable<(string, long, Func<long, MapSceneLimits>)> Limits(MapSceneLimits basis, MapSceneWork work, int tiles)
    {
        yield return ("tiles", tiles, n => basis with { MaxTiles = (int)n });
        yield return ("rows", work.MetadataRows, n => basis with { MaxMetadataRows = (int)n });
        yield return ("memberships", work.Memberships, n => basis with { MaxMemberships = (int)n });
        yield return ("bytes", work.RetainedBytes, n => basis with { MaxMetadataBytes = n });
        if (work.ScannedBytes > 0)
            yield return ("scanned", work.ScannedBytes, n => basis with { MaxScannedBytes = n });
    }

    static void Append(StringBuilder output, string scene, string form, string limit, long allowance, MapSceneSourceResult result)
    {
        var work = result.Work;
        Row(output, "S", scene, form, limit, Number(allowance), result.Status.ToString(), result.Source?.SourceGeneration ?? "-",
            Number(work.TileReads), Number(work.MetadataRows), Number(work.Memberships), Number(work.ScannedBytes), Number(work.RetainedBytes),
            result.Capacity?.LimitName ?? "-", result.Capacity?.Requested.ToString(CultureInfo.InvariantCulture) ?? "-",
            result.Capacity?.Allowance.ToString(CultureInfo.InvariantCulture) ?? "-", Number(work.RoofNameBytes));
        if (result.Source is not { } source || limit != "default")
            return;
        var data = source.Data;
        Row(output, "A", string.Join(',', source.RequiredAssetIds));
        foreach (var row in data.Metadata)
        {
            var box = row.Bounds is { } b ? new[] { b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ }.Select(v => Number(BitConverter.DoubleToInt64Bits(v)))
                : Enumerable.Repeat("-", 6);
            Row(output, ["R", Key(row.Key), Number(row.StorageOwner.X), Number(row.StorageOwner.Z), row.Digest, .. box]);
        }
        foreach (var owner in data.Owners.Values.OrderBy(row => row.Id, StringComparer.Ordinal))
            Row(output, "O", owner.Id, string.Join(',', owner.Resources.Select(Key)), string.Join(',', data.Dependencies[owner.Id]));
    }

    static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);
    static string Key(MapSceneResourceKey key) => key.Kind + ":" + key.Id;
    static void Row(StringBuilder output, params string[] cells) => output.AppendJoin('\t', cells).Append('\n');
}
