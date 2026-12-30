using System;
using System.Collections.Generic;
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
using KhaozEngine.Primitives;
using Xunit;
using Bounds = KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext.Bounds;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneFoliageDemandTraceTests
{
    const string TraceFile = "scene-foliage-demand.tsv";
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Window_demands_keep_chunk_order_dependency_scopes_and_first_limits()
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
            var scene = captured.Source!;
            Row(trace, "G", name, form, Number(scene.Data.FoliageMetadata.RuleChecks));
            foreach ((int x, int z, int width, double pad) in new (int, int, int, double)[]
            {
                (0, 0, 4, 0), (1, 6, 2, 0.25), (-8, -8, 2, 0), (48, -64, 5, 0), (0, 0, 0, 0), (128, 128, 32, 0.5),
            })
                Write(trace, scene, Scope(x, z, width, pad), x, z, width, pad);
            if (name == "shore")
            {
                foreach ((int chunks, long bytes) in new (int, long)[] { (0, 0), (100, 127) })
                {
                    var limits = new MapFoliageContextLimits(MaxChunkDescriptors: chunks);
                    using var admission = new MapSceneAdmission(new(MaxPreparedBytes: bytes), foliageLimits: limits).Enter();
                    var actual = MapFoliageGenerationContext.CaptureWindow(scene, Scope(0, 0, 4, 0), limits);
                    Assert.Equal(MapFoliageStatus.CapacityExceeded, actual.Status);
                    Assert.NotNull(actual.Capacity);
                    Row(trace, "E", Number(chunks), Number(bytes), actual.Capacity.LimitName,
                        actual.Capacity.Requested.ToString(CultureInfo.InvariantCulture), Number(actual.Capacity.Allowance),
                        Number(actual.Work.ChunkDescriptors));
                }
            }
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_WINDOW_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, TraceFile), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, TraceFile)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static MapSceneScope Scope(int x, int z, int width, double pad) => new(
        new(WorldFrame.Origin, new(-64, -64), new(64, 64), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
        new(x, -4, z, x + width, 4, z + width), MapSceneChannels.All, pad);

    static void Write(StringBuilder trace, MapSceneSource scene, MapSceneScope scope, int x, int z, int width, double pad)
    {
        var chunks = new List<string>();
        var owners = new HashSet<MapSceneResourceKey>();
        var seats = new Dictionary<MapSceneResourceKey, MapSurfaceScope>();
        Bounds? reads = null;
        var draw = scope.DiscoveryBounds;
        var metadata = scene.Data.FoliageMetadata;
        using var workspace = new MapSceneAdmission(new()).Workspace();
        var ownerQueries = new MapFoliageWindowMetadata.OwnerQueries(metadata, workspace, MapFoliageWindowMetadata.OwnerQueries.MaxCandidates);
        foreach (var layer in scene.Data.Foliage?.Layers ?? [])
        {
            ownerQueries.BeginLayer();
            foreach (var chunk in MapFoliageWindowChunks.Discover(layer, scene.Data.Assets, draw))
            {
                chunks.Add(FormattableString.Invariant($"{layer.Id}/{chunk.X}/{chunk.Z}"));
                if (MapFoliageDistribution.KnownOffRaster(layer, MapFoliageDistribution.Rectangle(layer, chunk)))
                    continue;
                var read = MapFoliageSupport.Scope(layer, chunk, metadata.FloorsFor(layer, chunk), metadata.Transforms).WorldRectangle();
                reads = Bounds.Union(reads, Bounds.Of(read));
                foreach (var owner in ownerQueries.OwnersFor(layer, read))
                {
                    owners.Add(owner);
                    if (ownerQueries.SeatFor(owner) is { } seat)
                        seats.TryAdd(owner, seat with { Limits = scope.Surfaces.Limits });
                }
                if (layer.Support.SurfaceId is { } surface) owners.Add(new("Surface", surface));
                if (layer.Support.SpaceId is { } room) owners.Add(new("Record", room));
            }
        }
        Bounds bounds = reads ?? new(draw.MinX, draw.MinZ, draw.MaxX, draw.MaxZ);
        var frame = WorldFrame.Nearest((float)((bounds.MinX + bounds.MaxX) / 2), (float)((bounds.MinZ + bounds.MaxZ) / 2));
        double ax = (double)frame.X * WorldFrame.Grid, az = (double)frame.Z * WorldFrame.Grid;
        var surfaces = new MapSurfaceScope(frame,
            new(MapFoliageSupport.Outward(bounds.MinX - ax, true), MapFoliageSupport.Outward(bounds.MinZ - az, true)),
            new(MapFoliageSupport.Outward(bounds.MaxX - ax, false), MapFoliageSupport.Outward(bounds.MaxZ - az, false)),
            null, null, Enum.GetValues<MapSurfaceRole>(), null, scope.Surfaces.Limits);
        var dependency = new MapSceneScope(surfaces, new(bounds.MinX, scope.DrawBounds.MinY, bounds.MinZ,
            bounds.MaxX, scope.DrawBounds.MaxY, bounds.MaxZ), reads is null ? 0 :
            MapSceneChannels.Terrain | MapSceneChannels.Rooms | MapSceneChannels.Annotations);
        Row(trace, "Q", Number(x), Number(z), Number(width), Number(BitConverter.DoubleToInt64Bits(pad)), scope.Digest,
            dependency.Digest, Number(chunks.Count), Number(ownerQueries.Candidates), string.Join(',', chunks),
            string.Join(',', owners.Select(key => key.Kind + ":" + key.Id)), seats.Count == 0 ? "-" : string.Join(',', seats.Values.Select(seat => seat.Digest)));
    }

    static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    static void Row(StringBuilder trace, params string[] cells) => trace.AppendJoin('\t', cells).Append('\n');
}
