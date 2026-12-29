using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Turned_water_query_keeps_the_managed_refusal_digest()
    {
        const string map = "packed-turned-cave";
        const string body = "a/lake";
        string json = File.ReadLines(MapPageTrace.Fixture("water-scoped-generated.tsv"))
            .First(row => row.StartsWith($"scope\t{map}\t", StringComparison.Ordinal)).Split('\t', 21)[20];
        var (document, assets) = PackedWater(map, json);
        using var source = MapDocumentSource.FromDocument(document);
        var captured = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets).Source);
        var rows = new StringBuilder();
        using var narrow = Acquire(11, -7, 13, -5);
        var water = Assert.IsType<MapWaterSet>(narrow.Scene.Water);
        Row(rows, "query", new MapWaterQuery(narrow.Scene.SurfaceView, water).WaterDigest);
        Trace("outside-window", narrow.Scene, new());
        Trace("body-piece-limit", narrow.Scene, new(MaxPieces: 0));
        using var wide = Acquire(-2, -18, 18, 2);
        Trace("source-face-limit", wide.Scene, new(Reads: new(MaxSourceFacesPerBound: 0)));
        Compare("water-query-refusals.tsv", rows);

        QueryScene Acquire(float x0, float z0, float x1, float z1)
        {
            var scene = Assert.IsType<MapScopedScene>(captured.Acquire(
                new(new(WorldFrame.Origin, new(x0, z0), new(x1, z1), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
                    new(x0, -100, z0, x1, 100, z1), MapSceneChannels.Water)).Scene);
            return new(scene, scene.PreparationOwnership);
        }

        void Trace(string label, MapScopedScene scene, MapWaterCompileLimits limits)
        {
            var compiled = MapWaterCompiler.Compile(scene.SurfaceView, Assert.IsType<MapWaterSet>(scene.Water), limits)
                .Single(row => row.BodyId == body);
            Row(rows, label, compiled.Status, compiled.Digest, FloatBits(compiled.SurfaceY),
                compiled.Work.FootprintCells, compiled.Work.BoundSlots, compiled.Work.BoundCells);
        }
    }

    [Fact]
    public void Earlier_water_failures_win_over_spatial_candidates()
    {
        var key = new MapPatchKey("floor", 0, 0);
        var room = new MapRecordRef("pond", key);
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('a', 64)));
        var patch = new MapSurfacePatch
        {
            Key = key, Width = 1, Depth = 1, Heights = [-200, -200, -200, -200],
            Cells = [new(1, 0, default, 0, default, default)], Presence = [1]
        };
        patch.Records.Add(new MapSpaceDoc("pond", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint("footprint", room, key, [0], new(MapBoundKind.SupportFloor, "floor", null),
            new(MapBoundKind.OpenTop, null, null)));
        set.Patches.Add(key, patch);
        var rows = new StringBuilder();
        Capture("unknown-before-known", false);
        Capture("first-known-before-tree-order", true);
        Compare("water-query-order.tsv", rows);

        void Capture(string label, bool posed)
        {
            var transforms = new Dictionary<string, MapEffectiveTransform>();
            if (posed)
                transforms.Add(MapEffectiveContext.Key(MapPrefabChildKind.WaterBody, "bad"), new(0, 0, 0, 0, 1));
            var view = MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(set, transforms, new string('c', 64)));
            var water = new MapWaterSet();
            water.Media.Add(new("water", MapWaterMediumKind.Water, .75f));
            water.Bodies.Add(new("bad", posed ? 1f : float.Epsilon, "water", "",
                new(frame, [new(posed ? -1 : 0, 0, 1, 1)], []), [room]));
            for (int rank = 0; rank < 24; rank++)
                water.Bodies.Add(new(FormattableString.Invariant($"ready-{rank}"), 1, "water", "",
                    new(frame, [new(0, 0, 1, 1)], []), [room]));
            var sample = new MapWaterQuery(view, water).SampleExact(new(new(1, 2), new(-1, 1), new(1, 2)));
            Row(rows, label, sample.Status);
        }
    }

    sealed record QueryScene(MapScopedScene Scene, IDisposable? Preparation) : IDisposable
    {
        public void Dispose() => Preparation?.Dispose();
    }
}
