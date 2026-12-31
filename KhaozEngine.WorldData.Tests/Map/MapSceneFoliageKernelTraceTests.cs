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
using KhaozEngine.Terrain;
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
        var chunkTrace = new StringBuilder();
        foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled", "loaded" })
        {
            string folder = Path.Combine(Fixture, "maps", name);
            string json = form == "whole" ? File.ReadAllText(Path.Combine(folder, "whole.json")) :
                MapDocumentFile.SaveText(MapDocumentFile.LoadTiled(Path.Combine(folder, "tiled")));
            Capture(trace, chunkTrace, name, form, json, folder);
        }
        string paint = File.ReadLines(Path.Combine(Fixture, "effective-products.tsv"))
            .Single(row => row.StartsWith("partial-paint-product\t", StringComparison.Ordinal)).Split('\t')[2];
        Capture(trace, chunkTrace, "cave", "paint", paint, Path.Combine(Fixture, "maps", "cave"));

        foreach (string scene in new[] { "rooms", "cave" })
            Capture(trace, chunkTrace, scene, "generated", MapScenePlantSeeds.WithFoliage(Fixture, scene, scene.Length),
                Path.Combine(Fixture, "maps", scene));
        for (int seed = 0; seed < 12; seed++)
            Capture(trace, chunkTrace, "cave", "generated", MapScenePlantSeeds.WithFoliage(Fixture, "cave", seed, painted: true),
                Path.Combine(Fixture, "maps", "cave"));

        string shore = Path.Combine(Fixture, "maps", "shore");
        foreach (bool door in new[] { false, true })
            Capture(trace, chunkTrace, "shore", "generated", MapScenePlantSeeds.ClearanceAllowance(shore, door),
                shore, clearanceOnly: true);

        Save(TraceFile, trace);
        Save("scene-plant-chunks.tsv", chunkTrace);
    }

    [Fact]
    public void SwappedClearanceRulesInvalidateOnlyTheChangedChunk()
    {
        var marks = new StringBuilder();
        var before = CaptureKeys("before", swapped: false, unrelatedTag: false);
        var swapped = CaptureKeys("swapped", swapped: true, unrelatedTag: false);
        var unrelated = CaptureKeys("unrelated", swapped: false, unrelatedTag: true);
        Assert.Equal(57, before.Count);
        Assert.Equal(70, swapped.Count);
        Assert.Equal(before, unrelated);
        Assert.NotEqual(before.Key, swapped.Key);
        Save("scene-plant-keys.tsv", marks);

        (int Count, string Key, string Columns) CaptureKeys(string name, bool swapped, bool unrelatedTag)
        {
            string folder = Path.Combine(Fixture, "maps", "shore");
            string json = MapScenePlantSeeds.ClearanceSwap(folder, swapped, unrelatedTag);
            var batch = Capture(marks, marks, "shore", "generated", json, folder, keysOnly: true)!;
            Assert.Equal(MapFoliageStatus.Complete, batch.Status);
            var words = new MapGroundWords();
            MapPlantInstanceTraceTests.Write(words, batch);
            string columns = words.Digest();
            Row(marks, name, Number(batch.Count), batch.DependencyDigest, columns, json);
            return (batch.Count, batch.DependencyDigest, columns);
        }
    }

    static void Save(string file, StringBuilder trace)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_WINDOW_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, file), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, file)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static MapFoliageInstanceBatch? Capture(StringBuilder trace, StringBuilder chunkTrace, string name, string form,
        string json, string folder, bool keysOnly = false, bool clearanceOnly = false)
    {
        json = JsonNode.Parse(json)!.ToJsonString();
        var doc = MapDocumentFile.LoadText(json);
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        using var source = form == "tiled" ? MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled")) : MapDocumentSource.FromDocument(doc);
        var captured = MapSceneSource.Capture(source, assets);
        Assert.Equal(MapSceneSourceStatus.Ready, captured.Status);
        var generation = captured.Source!;

        var caps = keysOnly || clearanceOnly ? new MapQueryLimits() : new MapQueryLimits(MaxCandidatePatches: 12, MaxRecordReads: 5);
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
        if (keysOnly) return MapFoliageDistribution.GenerateInstances(window, "bank", new(0, 0), new());
        if (clearanceOnly)
        {
            Row(chunkTrace, "V", name, json);
            var key = new MapFoliageChunkKey(0, 0);
            var limits = new MapFoliageLimits();
            var initial = CaptureChunk(chunkTrace, window, "bank", key, limits);
            Assert.Equal(MapFoliageStatus.Complete, initial.Batch.Status);
            Assert.True(initial.Used > 0);
            Assert.True(initial.TargetQuestions > 0);
            var at = CaptureChunk(chunkTrace, window, "bank", key, limits, initial.Used);
            var over = CaptureChunk(chunkTrace, window, "bank", key, limits, initial.Used - 1);
            Assert.Equal(MapFoliageStatus.Complete, at.Batch.Status);
            Assert.Equal(initial.Used, at.Used);
            Assert.Equal(MapFoliageStatus.CapacityExceeded, over.Batch.Status);
            Assert.Equal(new MapSceneCapacity(MapFoliageClearanceWork.Name, initial.Used, initial.Used - 1),
                over.Batch.Capacity);
            Assert.Equal(0, over.Batch.Count);
            return null;
        }
        bool generated = form == "generated";
        if (!generated)
            Row(trace, "G", name, form, Number(new MapSceneInventory().Product(product)), Number(window.InventoryBytes),
                kernel.SnapshotId, window.SnapshotId, json);
        if (foliage is not null)
        {
            foreach (string mode in generated ? ["roomy"] : new[] { "scoped", "roomy", "seat-refusal" })
            {
                var query = mode == "scoped" ? caps : mode == "roomy" ? new MapQueryLimits() :
                    new MapQueryLimits(MaxSupportIntersections: 0);
                var inputs = new MapFoliageInputKernel(foliage, assets, product, product.SurfaceSource,
                    generation.Data.FoliageMetadata, query);
                var chunkWindow = new MapWindowFoliageContext(inputs, generation, scope, witness, chunks, window.Work);
                if (generated) Row(chunkTrace, "V", name, json);
                else Row(chunkTrace, "G", name, form, mode);
                foreach (var layer in foliage.Layers)
                {
                    CaptureChunks(chunkTrace, chunkWindow, layer, mode == "roomy");
                    if (mode == "roomy") CaptureAreas(chunkTrace, chunkWindow, layer.Id);
                }
            }
        }
        if (generated) return null;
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
        return null;
    }

    static void CaptureChunks(StringBuilder trace, MapWindowFoliageContext window, MapFoliageLayer layer, bool boundaries)
    {
        var keys = window.ChunksFor(layer.Id).ToArray();
        var centre = new MapFoliageChunkKey(0, 0);
        var limits = new MapFoliageLimits();
        foreach (var key in keys.Append(new(10_000, 10_000)))
        {
            var batch = CaptureChunk(trace, window, layer.Id, key, limits).Batch;
            if (batch.Status == MapFoliageStatus.Complete)
                Row(trace, "B", layer.Id, Number(key.X), Number(key.Z),
                    MapFoliageBatchScope.Digest(window, layer, key, batch.DependencyDigest));
        }
        if (!boundaries || !keys.Contains(centre)) return;
        long bytes = 0, peak = 0;
        var measured = MapFoliageDistribution.GenerateInstances(window, layer.Id, centre, limits with
        {
            AllocateInstances = charge => { bytes += charge; peak = Math.Max(bytes, peak); },
            ReleaseInstances = charge => bytes -= charge,
        });
        var work = measured.Work;
        foreach (int difference in new[] { -1, 0 })
        {
            if (work.Candidates > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxCandidates = (int)work.Candidates + difference });
            if (work.Samples > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxSamples = (int)work.Samples + difference });
            if (work.PrepareScopes > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxPrepareScopes = (int)work.PrepareScopes + difference });
            if (work.Faces > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxFaces = (int)work.Faces + difference });
            if (work.RuleCandidates > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxRuleCandidates = (int)work.RuleCandidates + difference });
            if (work.MaskCandidates > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxMaskCandidates = (int)work.MaskCandidates + difference });
            if (peak > 0)
                CaptureChunk(trace, window, layer.Id, centre, limits with { MaxQueryRetainedBytes = peak + difference });
        }
        CaptureChunk(trace, window, layer.Id, centre, limits with { MaxQueryRetainedBytes = 255 });
    }

    static (MapFoliageInstanceBatch Batch, int Used, int TargetQuestions) CaptureChunk(StringBuilder trace,
        MapWindowFoliageContext window, string layer, MapFoliageChunkKey key, MapFoliageLimits limits,
        int? clearanceLimit = null)
    {
        var clearance = new MapFoliageClearanceWork(clearanceLimit ?? MapFoliageClearanceWork.MaxWork);
        var observed = new MapFoliageEvaluationWork { ClearanceForTests = clearance };
        using var measurement = observed.ObserveForTests();
        var batch = MapFoliageDistribution.GenerateInstances(window, layer, key, limits);
        var words = new MapGroundWords();
        MapPlantInstanceTraceTests.Write(words, batch);
        var work = batch.Work;
        Row(trace, "C", layer, Number(key.X), Number(key.Z), Number(limits.MaxCandidates), Number(limits.MaxSamples),
            Number(limits.MaxPrepareScopes), Number(limits.MaxFaces), Number(limits.MaxQueryRetainedBytes),
            Number(limits.MaxRuleCandidates), Number(limits.MaxMaskCandidates), Number((int)batch.Status),
            Number(batch.Count), words.Digest(), batch.DependencyDigest, DescribeWork(work),
            clearanceLimit is { } limit ? Number(limit) : "-", Number(clearance.Used), Capacity(batch.Capacity));
        return (batch, clearance.Used, observed.TargetQuestions);
    }

    internal static string DescribeWork(MapFoliageWork work) =>
        Field(new[] { work.Candidates, work.Samples, work.PrepareScopes, work.Faces, work.RuleCandidates,
            work.MaskCandidates, work.SurfaceQueries, work.RetainedBytes }.Select(Number));

    static void CaptureAreas(StringBuilder trace, MapWindowFoliageContext window, string layer)
    {
        var area = new RectArea(-1, -1, 4, 2);
        var limits = new MapFoliageLimits();
        var result = CaptureArea(trace, window, layer, limits, area);
        foreach (var budget in new[]
        {
            limits with { MaxQueryChunks = 1 },
            limits with { MaxQueryChunks = 2 },
            limits with { MaxSamples = 0 },
            limits with { MaxQuerySamples = Math.Max(0, result.Work.Samples - 1) },
            limits with { MaxQueryRetainedBytes = Math.Max(0, result.Work.RetainedBytes - 1) },
            limits with { MaxQueryChunks = 2, MaxQuerySamples = result.Work.Samples, MaxQueryRetainedBytes = result.Work.RetainedBytes },
        })
            CaptureArea(trace, window, layer, budget, area);
    }

    static MapFoliageQueryResult CaptureArea(StringBuilder trace, MapWindowFoliageContext window,
        string layer, MapFoliageLimits limits, RectArea area)
    {
        var clearance = new MapFoliageClearanceWork();
        using var measurement = new MapFoliageEvaluationWork { ClearanceForTests = clearance }.ObserveForTests();
        var result = MapFoliageDistribution.Query(window, layer, area, limits);
        var words = new MapGroundWords();
        foreach (var batch in result.Batches)
        {
            words.Add(batch.Chunk.X);
            words.Add(batch.Chunk.Z);
            MapPlantGroundTraceTests.Text(words, batch.DependencyDigest);
            MapPlantGroundTraceTests.Text(words, DescribeWork(batch.Work));
            words.Add(batch.Samples.Count);
            foreach (var sample in batch.Samples)
            {
                words.Add(sample.Key.Address.X);
                words.Add(sample.Key.Address.Z);
                MapPlantGroundTraceTests.Text(words, sample.Key.Address.SupportOwnerId!);
                MapPlantGroundTraceTests.Text(words, sample.AssetId);
                words.Add(sample.Position);
                for (int row = 0; row < 4; row++)
                    for (int column = 0; column < 4; column++)
                        words.Add(sample.Transform[row, column]);
                words.Add(sample.ThinningRank);
            }
        }
        Row(trace, "Q", layer, Number(limits.MaxQueryChunks), Number(limits.MaxQuerySamples),
            Number(limits.MaxQueryRetainedBytes), Number(limits.MaxSamples), Number((int)result.Status),
            DescribeWork(result.Work), words.Digest(), Number(clearance.Used), Capacity(result.Capacity));
        return result;
    }

    static string Capacity(MapSceneCapacity? capacity) => capacity is null ? "-" :
        FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");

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
