using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneFoliageKernelTraceTests
{
    const string TraceFile = "scene-foliage-kernel.tsv";
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Scoped_foliage_inputs_agree_over_the_retained_product()
    {
        var trace = new StringBuilder();
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled", "loaded" })
        {
            string folder = Path.Combine(Fixture, "maps", name);
            string json = form == "whole" ? File.ReadAllText(Path.Combine(folder, "whole.json")) :
                MapDocumentFile.SaveText(MapDocumentFile.LoadTiled(Path.Combine(folder, "tiled")));
            Capture(trace, name, form, json, folder);
        }
        string paint = File.ReadLines(Path.Combine(Fixture, "effective-products.tsv"))
            .Single(row => row.StartsWith("partial-paint-product\t", StringComparison.Ordinal)).Split('\t')[2];
        Capture(trace, "cave", "paint", paint, Path.Combine(Fixture, "maps", "cave"));

        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_WINDOW_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, TraceFile), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, TraceFile)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static void Capture(StringBuilder trace, string name, string form, string json, string folder)
    {
        json = JsonNode.Parse(json)!.ToJsonString();
        var doc = MapDocumentFile.LoadText(json);
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        using var source = form == "tiled" ? MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled")) : MapDocumentSource.FromDocument(doc);
        var captured = MapSceneSource.Capture(source, assets);
        Assert.Equal(MapSceneSourceStatus.Ready, captured.Status);
        var generation = captured.Source!;

        var caps = new MapQueryLimits(MaxCandidatePatches: 12, MaxRecordReads: 5);
        var surfaceScope = new MapSurfaceScope(WorldFrame.Origin, new(-2, -2), new(4, 4), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, caps);
        var scope = new MapSceneScope(surfaceScope, new(-2, -4, -2, 4, 4, 4), MapSceneChannels.All);
        var product = MapEffectiveResolutionKernel.Resolve(MapEffectiveResolutionInput.FromDocument(doc, "product-trace"), assets);
        MapFoliageSet? foliage = null;
        if (doc.Foliage is not null)
        {
            var acquired = MapFoliageGenerationContext.CaptureWindow(generation, scope with { Surfaces = surfaceScope with { Limits = new() } });
            Assert.Equal(MapFoliageStatus.Complete, acquired.Status);
            foliage = ((IMapFoliageInputs)acquired.Context!).Foliage;
        }
        var kernel = new MapFoliageInputKernel(foliage, assets, product, product.SurfaceSource,
            generation.Data.FoliageMetadata, caps);
        var chunks = (foliage?.Layers ?? []).SelectMany(layer =>
            MapFoliageWindowChunks.Discover(layer, assets, scope.DiscoveryBounds).Select(key => (Layer: layer, Chunk: key))).ToArray();
        MapSceneResourceKey[] present = [new("Surface", "floor")];
        var witness = new MapSceneWitness(generation.ClosureHash, generation.SourceGeneration, scope.Digest, present, present, [], [], true, false);
        var window = new MapWindowFoliageContext(kernel, generation, scope, witness, chunks, new(0, chunks.Length, 0, 0, 0, 0, 0));
        Row(trace, "G", name, form, Number(new MapSceneInventory().Product(product)), Number(window.InventoryBytes),
            kernel.SnapshotId, window.SnapshotId, json);
        IMapFoliageInputs input = window;
        var read = input.Acquire(surfaceScope with { Limits = new() });
        Row(trace, "A", Number(read.Scope.Limits.MaxCandidatePatches), Number(read.Scope.Limits.MaxRecordReads));
        var paint = input.PaintFor(surfaceScope);
        Row(trace, "P", Field(paint.Select(row => row.Key + "=" + row.Value.Digest)));
        foreach (var layer in foliage?.Layers ?? [])
        {
            var key = new MapFoliageChunkKey(0, 0);
            var density = input.DensityDigests(layer).OrderBy(row => row.Key.Z).ThenBy(row => row.Key.X);
            var floors = input.SupportFloorsFor(layer, key);
            var rectangle = new MapFoliageRect(-2, -2, 4, 4);
            var placements = input.PlacementsIn(rectangle, out long blockers);
            var masks = input.ClearanceOwners.Masks(layer.Id, rectangle, out long maskCount);
            var offWindow = Assert.Throws<MapFoliageRefusal>(() => input.RequireChunk(layer, new(10000, 10000)));
            Row(trace, "L", layer.Id, Field(density.Select(row => FormattableString.Invariant($"{row.Key.X}/{row.Key.Z}={row.Value}"))),
                Field(floors.Select(floor => floor.Id)), Field(placements.Select(placement => placement.AssetId + "/" + Field(placement.Tags))),
                Number(blockers), Field(masks.Select(mask => Seat(input, layer, mask))), Number(maskCount),
                Number((int)offWindow.Status));
        }
    }

    static string Seat(IMapFoliageInputs input, MapFoliageLayer layer, MapFoliageOwners.MaskOwner mask)
    {
        var work = MapFoliageSupport.NoWork;
        try
        {
            string seat = input.ClearanceOwners.Seated(layer, mask.Mask.Owner, mask.Pose, new(), ref work, []);
            return mask.Mask.Id + "=0/" + seat;
        }
        catch (MapFoliageRefusal refused)
        {
            return mask.Mask.Id + "=" + Number((int)refused.Status) + "/";
        }
    }

    static string Field(IEnumerable<string> values)
    {
        string result = string.Join(',', values);
        return result.Length == 0 ? "-" : result;
    }

    static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    static void Row(StringBuilder trace, params string[] cells) => trace.AppendJoin('\t', cells).Append('\n');
}
