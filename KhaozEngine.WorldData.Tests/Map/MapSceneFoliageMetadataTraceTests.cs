using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;
using Bounds = KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext.Bounds;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneFoliageMetadataTraceTests
{
    const string TraceFile = "scene-foliage-metadata.tsv";
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Window_proxies_and_support_floors_match_across_storage_forms()
    {
        var trace = new StringBuilder();
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled", "loaded" })
        {
            string folder = Path.Combine(Fixture, "maps", name);
            using var source = form switch
            {
                "tiled" => MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled")),
                "loaded" => MapDocumentSource.FromDocument(MapDocumentFile.LoadTiled(Path.Combine(folder, "tiled"))),
                _ => MapDocumentSource.FromDocument(MapDocumentFile.Load(Path.Combine(folder, "whole.json"))),
            };
            var closure = MapAssetClosure.Load(source.Manifest.NativeAssets, new MapDirectoryAssetSource(folder));
            var captured = MapSceneSource.Capture(source, closure);
            Assert.Equal(MapSceneSourceStatus.Ready, captured.Status);
            var data = captured.Source!.Data;
            Row(trace, "G", name, form, Number(data.Foliage?.Layers.Count ?? 0));
            foreach (MapFoliageLayer layer in data.Foliage?.Layers ?? [])
                CaptureWindows(trace, data.FoliageMetadata, layer);
        }

        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_WINDOW_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, TraceFile), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, TraceFile)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static void CaptureWindows(StringBuilder trace, MapFoliageWindowMetadata metadata, MapFoliageLayer layer)
    {
        using var workspace = new MapSceneAdmission(new()).Workspace();
        var ownerQueries = new MapFoliageWindowMetadata.OwnerQueries(metadata, workspace, MapFoliageWindowMetadata.OwnerQueries.MaxCandidates);
        for (int seed = 0; seed < 12; seed++)
        {
            ownerQueries.BeginLayer();
            int x = seed < 4 ? 0 : (seed * 17) % 31 - 15;
            int z = seed < 4 ? 0 : (seed * 11) % 23 - 11;
            int width = new[] { 4, 1, 32, 1024 }[seed % 4];
            int cx = seed < 8 ? 0 : seed % 3 - 1;
            int cz = seed < 8 ? 0 : seed % 4 - 2;
            var chunk = new MapFoliageChunkKey(cx, cz);
            var rect = new MapExactRect(new(x, 1), new(z, 1), new(x + width, 1), new(z + width, 1));
            var owners = ownerQueries.OwnersFor(layer, rect).ToArray();
            var floors = metadata.FloorsFor(layer, chunk);
            var support = MapFoliageSupport.Scope(layer, chunk, floors, metadata.Transforms);
            var seats = owners.Select(owner => ownerQueries.SeatFor(owner) is { } seat ? Scope(seat) : "-");
            Row(trace, "Q", layer.Id, Number(cx), Number(cz), Number(x), Number(z), Number(width),
                string.Join(',', floors.Select(floor => floor.Id)), Scope(support),
                string.Join(',', owners.Select(owner => owner.Kind + ":" + owner.Id)), string.Join(';', seats),
                Number(metadata.MaskCandidates(layer.Id, new(x, z, x + width, z + width))),
                Number(metadata.PlacementCandidates(new Bounds(x, z, x + width, z + width))));
        }
    }

    static string Scope(MapSurfaceScope scope) => string.Join(',', Number(scope.Frame.X), Number(scope.Frame.Z),
        Number(BitConverter.SingleToInt32Bits(scope.LocalMin.X)), Number(BitConverter.SingleToInt32Bits(scope.LocalMin.Y)),
        Number(BitConverter.SingleToInt32Bits(scope.LocalMax.X)), Number(BitConverter.SingleToInt32Bits(scope.LocalMax.Y)));

    static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    static void Row(StringBuilder trace, params string[] cells) => trace.AppendJoin('\t', cells).Append('\n');
}
