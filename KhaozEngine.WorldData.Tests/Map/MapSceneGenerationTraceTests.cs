using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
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
        // The map, its own building and a distant one name the door of the last map a roof.
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked", "roof-thrice" })
        foreach (string form in scene == "roof-thrice" ? new[] { "whole" } : ["whole", "tiled"])
        {
            string folder = Path.Combine(Fixture, "maps", scene);
            string file = scene == "roof-thrice" ? Path.Combine(Fixture, "placement-cell-roof-thrice.json") : Path.Combine(folder, "whole.json");
            using var source = form == "whole"
                ? MapDocumentSource.FromDocument(MapDocumentFile.ReadTextContents(
                    File.ReadAllText(file), new(), "scene generation"))
                : MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            var assets = MapAssetClosure.Load(source.Manifest.NativeAssets, scene == "roof-thrice" ? new MapScenesUnionAssets(Fixture) : new MapDirectoryAssetSource(folder));
            var result = MapSceneSource.Capture(source, assets);
            Append(output, scene, form, "default", 0, result);
            if (result.Status != MapSceneSourceStatus.Ready || scene is not ("shore" or "roof-thrice"))
                continue;
            var limits = new MapSceneLimits();
            foreach (var (name, value, choose) in Limits(limits, result.Work, source.Tiles.Entries.Count))
            {
                Append(output, scene, form, name, value, MapSceneSource.Capture(source, assets, choose(value)));
                Append(output, scene, form, name, value - 1, MapSceneSource.Capture(source, assets, choose(value - 1)));
            }
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_GENERATION_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, "scene-generation.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "scene-generation.tsv")).ReplaceLineEndings("\n"), output.ToString());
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
            var b = row.Bounds;
            Row(output, "R", Key(row.Key), Number(row.StorageOwner.X), Number(row.StorageOwner.Z), row.Digest,
                Number(BitConverter.DoubleToInt64Bits(b.MinX)), Number(BitConverter.DoubleToInt64Bits(b.MinY)),
                Number(BitConverter.DoubleToInt64Bits(b.MinZ)), Number(BitConverter.DoubleToInt64Bits(b.MaxX)),
                Number(BitConverter.DoubleToInt64Bits(b.MaxY)), Number(BitConverter.DoubleToInt64Bits(b.MaxZ)));
        }
        foreach (var owner in data.Owners.Values.OrderBy(row => row.Id, StringComparer.Ordinal))
            Row(output, "O", owner.Id, string.Join(',', owner.Resources.Select(Key)), string.Join(',', data.Dependencies[owner.Id]));
    }

    static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);
    static string Key(MapSceneResourceKey key) => key.Kind + ":" + key.Id;
    static void Row(StringBuilder output, params string[] cells) => output.AppendJoin('\t', cells).Append('\n');
}
