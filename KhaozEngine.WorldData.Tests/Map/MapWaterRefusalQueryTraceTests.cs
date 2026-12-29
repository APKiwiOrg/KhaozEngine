using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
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

    sealed record QueryScene(MapScopedScene Scene, IDisposable? Preparation) : IDisposable
    {
        public void Dispose() => Preparation?.Dispose();
    }
}
