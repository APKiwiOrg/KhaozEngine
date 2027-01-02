using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes what one plant window answers as a whole: the capture, its refusals and every chunk.</summary>
public sealed class MapScenePlantWindowTraceTests
{
    const string TraceFile = "scene-plant-window.tsv";
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    // The order of the columns that a limit row carries.
    const int Source = 0, Chunks = 1, Placements = 2, Patches = 3, Paint = 4, Selected = 5, Bytes = 6, Faces = 7,
        Scopes = 8, Owner = 9;

    static long[] Roomy() =>
        [134_217_728, 65_536, 65_536, 65_536, 4096, 4096, 67_108_864, 262_144, 256, 1_048_576];

    static readonly (float MinX, float MinZ, float MaxX, float MaxZ)[] Windows =
        [(-8, -8, 16, 12), (-2, -2, 4, 4), (1, 0, 2, 1), (100, 100, 101, 101)];

    [Fact]
    public void A_whole_plant_window_agrees_with_the_managed_capture_and_chunks()
    {
        var trace = new StringBuilder();
        foreach (string form in new[] { "whole", "tiled" })
        {
            using var shore = Open("shore", form);
            Row(trace, "M", "shore", form);
            foreach (var window in Windows) Window(trace, shore.Generation, window, Roomy(), chunks: true);
        }
        using (var river = Open("river", "whole"))
        {
            Row(trace, "M", "river", "whole");
            Window(trace, river.Generation, Windows[0], Roomy(), chunks: true);
        }
        foreach (var (name, seed) in new[] { ("cave", 3), ("cave", 1), ("river", 1), ("rooms", 5), ("stacked", 1) })
        {
            string json = JsonNode.Parse(MapScenePlantSeeds.WithFoliage(Fixture, name, seed, painted: name == "cave"))!
                .ToJsonString();
            using var generated = OpenText(name, json);
            Row(trace, "M", name, "generated", json);
            foreach (var window in Windows.Take(2)) Window(trace, generated.Generation, window, Roomy(), chunks: true);
        }
        foreach (string form in new[] { "whole", "tiled" })
        {
            using var shore = Open("shore", form);
            Row(trace, "M", "shore", form);
            Boundaries(trace, shore.Generation, Windows[1]);
        }
        // A generated room reserves patches that discovery did not name, so its last refusals come from a surface session.
        string rooms = JsonNode.Parse(MapScenePlantSeeds.WithFoliage(Fixture, "rooms", 5, painted: false))!.ToJsonString();
        using (var generated = OpenText("rooms", rooms))
        {
            Row(trace, "M", "rooms", "generated", rooms);
            foreach (int limit in new[] { Patches, Selected })
            {
                long least = Least(generated.Generation, Windows[1], limit);
                Assert.True(least > 0);
                Window(trace, generated.Generation, Windows[1], With(limit, least - 1));
                Window(trace, generated.Generation, Windows[1], With(limit, least));
            }
        }
        // Only a painted map can meet the paint ceiling.
        string painted = JsonNode.Parse(MapScenePlantSeeds.WithFoliage(Fixture, "cave", 3, painted: true))!.ToJsonString();
        using (var cave = OpenText("cave", painted))
        {
            Row(trace, "M", "cave", "generated", painted);
            long least = Least(cave.Generation, Windows[1], Paint);
            Assert.True(least > 0);
            Window(trace, cave.Generation, Windows[1], With(Paint, least - 1));
            Window(trace, cave.Generation, Windows[1], With(Paint, least));
        }
        foreach (string form in new[] { "whole", "tiled" })
        {
            using var yard = Open("yard", form);
            Row(trace, "M", "yard", form);
            Window(trace, yard.Generation, Windows[1], Roomy(), chunks: true);
            if (form == "whole") ChangedBuildings(trace, yard.Generation, Windows[1]);
        }
        // What its ground names stands in a patch with records of ground that no window here reads.
        foreach (string form in new[] { "whole", "tiled" })
        {
            using var ledge = Open("ledge", form);
            Row(trace, "M", "ledge", form);
            foreach (var window in new[] { Windows[1], (-4, -4, 70, 4) }) Window(trace, ledge.Generation, window, Roomy(), chunks: true);
        }
        foreach (var (name, record, window) in new[]
        {
            ("shore", FarRecord.ChainOfOtherGround, Windows[1]), ("yard", FarRecord.ChainOfOtherGround, Windows[1]),
            ("shore", FarRecord.StripOfTwoWindows, (-2, -2, 100, 4)), ("shore", FarRecord.RingOverNoGround, (-2, -2, 100, 4)),
            ("shore", FarRecord.LineBehindARow, (-2, -2, 250, 4)), ("shore", FarRecord.WallBehindHeights, (-2, -2, 100, 4)),
        })
        {
            string json = MapScenesFarPatch.Text(name, record);
            using var far = OpenText(name, json);
            Row(trace, "M", name, "generated", json);
            Window(trace, far.Generation, window, Roomy(), chunks: true);
        }
        Damaged(trace);
        Save(trace);
    }

    static void Boundaries(StringBuilder trace, MapSceneSource generation,
        (float MinX, float MinZ, float MaxX, float MaxZ) window)
    {
        // Each count at its last refused and its first accepted allowance.
        foreach (int limit in new[] { Source, Chunks, Placements, Patches, Paint, Selected, Faces, Scopes, Owner })
        {
            long least = Least(generation, window, limit);
            if (least > 0) Window(trace, generation, window, With(limit, least - 1));
            Window(trace, generation, window, With(limit, least));
        }
        Window(trace, generation, window, With(Bytes, 0));
        Window(trace, generation, window, With(Bytes, Least(generation, window, Bytes)), peak: true);

        // Several refusals at once show which one comes first.
        long[] counts = Roomy();
        foreach (int limit in new[] { Source, Chunks, Placements, Patches, Paint, Selected, Faces, Scopes, Owner })
            counts[limit] = 0;
        Window(trace, generation, window, counts);
        foreach (int limit in new[] { Chunks, Owner, Placements, Selected, Source, Scopes, Patches })
        {
            counts[limit] = Roomy()[limit];
            Window(trace, generation, window, (long[])counts.Clone());
        }
    }

    /// <summary>The refusals and the byte peak that only a window over changed buildings shows.</summary>
    static void ChangedBuildings(StringBuilder trace, MapSceneSource generation,
        (float MinX, float MinZ, float MaxX, float MaxZ) window)
    {
        long faces = Least(generation, window, Faces);
        Assert.True(faces > 0);
        Window(trace, generation, window, With(Faces, faces - 1));
        Window(trace, generation, window, With(Placements, Least(generation, window, Placements) - 1));
        long[] least = With(Faces, faces);
        least[Bytes] = Least(generation, window, Bytes);
        Window(trace, generation, window, least, peak: true);

        // The search meets no owner near these chunks, so it passes at zero and the next ceiling refuses.
        long[] starved = new long[Roomy().Length];
        starved[Chunks] = Roomy()[Chunks];
        starved[Bytes] = Roomy()[Bytes];
        Window(trace, generation, window, starved);
    }

    static long[] With(int limit, long allowance)
    {
        long[] limits = Roomy();
        limits[limit] = allowance;
        return limits;
    }

    static long Least(MapSceneSource generation, (float MinX, float MinZ, float MaxX, float MaxZ) window, int limit)
    {
        long low = 0, high = Roomy()[limit];
        while (low < high)
        {
            long middle = low + (high - low) / 2;
            if (Capture(generation, window, With(limit, middle)).Result.Status == MapFoliageStatus.Complete)
                high = middle;
            else low = middle + 1;
        }
        return low;
    }

    static void Damaged(StringBuilder trace)
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "shore");
        var original = MapSurfaceSessionFolder.Snapshot(Path.Combine(folder, "tiled"));
        string temp = Directory.CreateTempSubdirectory("plant-window-damage-").FullName;
        try
        {
            foreach (string damage in new[] { "mp0", "bp0~0", "bm0~7", "mm0" })
                foreach (bool starved in new[] { false, true })
                {
                    MapSurfaceSessionFolder.Restore(temp, original);
                    using var source = MapDocumentSource.OpenTiled(temp);
                    var generation = MapScenesWindow.Open(source, MapScenesStorage.ReadAssets(folder, source.Manifest));
                    MapSurfaceSessionFolder.Damage(temp, damage);
                    Row(trace, "D", damage);
                    Window(trace, generation, Windows[1], starved ? With(Chunks, 0) : Roomy());
                }
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    static (MapWindowFoliageContextResult Result, long Peak) Capture(MapSceneSource generation,
        (float MinX, float MinZ, float MaxX, float MaxZ) window, long[] limits)
    {
        var scope = Scope(window);
        var scene = generation.Data.Limits with
        {
            MaxSelectedResources = (int)limits[Selected], MaxPreparedBytes = limits[Bytes],
            MaxPreparedFaces = (int)limits[Faces], MaxPatchScopes = (int)limits[Scopes],
        };
        var context = new MapFoliageContextLimits(limits[Source], (int)limits[Chunks], (int)limits[Placements],
            (int)limits[Patches], (int)limits[Paint]);
        var admission = new MapSceneAdmission(scene, foliageLimits: context);
        using var activation = admission.Enter();
        var result = MapFoliageWindowCapture.Capture(generation, scope, context, (int)limits[Owner]);
        return (result, admission.PeakBytes);
    }

    static MapSceneScope Scope((float MinX, float MinZ, float MaxX, float MaxZ) window) =>
        new(new(WorldFrame.Origin, new(window.MinX, window.MinZ), new(window.MaxX, window.MaxZ), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(window.MinX, -64, window.MinZ, window.MaxX, 32, window.MaxZ), MapSceneChannels.All);

    static void Window(StringBuilder trace, MapSceneSource generation,
        (float MinX, float MinZ, float MaxX, float MaxZ) window, long[] limits, bool chunks = false, bool peak = false)
    {
        var (result, bytes) = Capture(generation, window, limits);
        var work = result.Work;
        var cells = new List<string>
        {
            "W", Number(window.MinX), Number(window.MinZ), Number(window.MaxX), Number(window.MaxZ),
            string.Join(',', limits.Select(Number)), Number((int)result.Status),
            result.Capacity is { } refused
                ? FormattableString.Invariant($"{refused.LimitName},{refused.Requested},{refused.Allowance}")
                : "-",
            string.Join(',', new[] { work.SourceUtf8Bytes, work.ChunkDescriptors, work.Placements, work.SurfacePatches,
                work.PaintTargets }.Select(Number)),
        };
        if (result.Context is not { } context)
        {
            Row(trace, [.. cells]);
            return;
        }
        var witness = context.Witness;
        var layers = ((IMapFoliageInputs)context).Foliage?.Layers ?? [];
        var keys = layers.SelectMany(layer => context.ChunksFor(layer.Id).Select(key => (Layer: layer, Chunk: key)))
            .ToArray();
        cells.AddRange([
            witness.ScopeDigest, witness.SourceGeneration, witness.ClosureHash,
            witness.CompleteForScope ? "1" : "0", witness.WholeWorldComplete ? "1" : "0",
            Keys(witness.Required), Keys(witness.Present), Keys(witness.KnownEmpty), Keys(witness.Unavailable),
            Field(keys.Select(row => FormattableString.Invariant($"{row.Layer.Id}/{row.Chunk.X}/{row.Chunk.Z}"))),
            context.SnapshotId, Number(context.InventoryBytes), Number(peak ? bytes : 0),
        ]);
        Row(trace, [.. cells]);
        if (!chunks) return;
        foreach (var (layer, key) in keys)
        {
            var batch = MapFoliageDistribution.GenerateInstances(context, layer.Id, key, new MapFoliageLimits());
            var words = new MapGroundWords();
            MapPlantInstanceTraceTests.Write(words, batch);
            Row(trace, "C", layer.Id, Number(key.X), Number(key.Z), Number((int)batch.Status), Number(batch.Count),
                words.Digest(), batch.DependencyDigest.Length == 0 ? "-" : batch.DependencyDigest,
                MapSceneFoliageKernelTraceTests.DescribeWork(batch.Work));
            // A refused chunk ends the window, as it ends the renderer's replacement.
            if (batch.Status != MapFoliageStatus.Complete) return;
        }
    }

    sealed record Opened(MapDocumentSource Document, MapSceneSource Generation) : IDisposable
    {
        public void Dispose() => Document.Dispose();
    }

    static Opened Open(string name, string form)
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, name);
        var source = form == "tiled" ? MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"))
            : MapDocumentSource.FromDocument(MapDocumentFile.Load(Path.Combine(folder, "whole.json")));
        var assets = MapScenesStorage.ReadAssets(folder, source.Manifest);
        return new(source, MapScenesWindow.Open(source, assets));
    }

    static Opened OpenText(string name, string json)
    {
        var source = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(json));
        var assets = MapScenesStorage.ReadAssets(Path.Combine(MapScenesStorage.Fixtures, name), source.Manifest);
        return new(source, MapScenesWindow.Open(source, assets));
    }

    static string Keys(IReadOnlyList<MapSceneResourceKey> keys) => Field(keys.Select(key => key.Kind + ":" + key.Id));
    static string Field(IEnumerable<string> values)
    {
        string result = string.Join(',', values);
        return result.Length == 0 ? "-" : result;
    }
    static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    static string Number(float value) => value.ToString(CultureInfo.InvariantCulture);
    static void Row(StringBuilder trace, params string[] cells) => trace.AppendJoin('\t', cells).Append('\n');

    static void Save(StringBuilder trace)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_WINDOW_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, TraceFile), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, TraceFile)).ReplaceLineEndings("\n"), trace.ToString());
    }
}
