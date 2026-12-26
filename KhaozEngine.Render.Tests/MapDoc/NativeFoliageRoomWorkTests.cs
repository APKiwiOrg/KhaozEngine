using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class NativeMapFoliageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2291")]
    public void NativeGeneration_OnlySelectionsInTouchedRoomCellsGrowWithDensity(bool room)
    {
        int sparse = Run(0.5f);
        int dense = Run(0.25f);
        if (room) Assert.True(dense > sparse);
        else Assert.Equal(sparse, dense);

        int Run(float spacing)
        {
            using var fixture = new Fixture(roomSpacing: spacing, cellWork: true, smallRoom: room);
            var layer = MapFoliageDistribution.Layer(fixture.Context, "cover");
            var area = MapFoliageDistribution.Rectangle(layer, new(0, 0));
            var range = MapFoliageLatticeRange.Of(area.MinX, area.MinZ, area.MaxX, area.MaxZ, layer.Spacing);
            var evaluator = GroundCoverDistribution.Prepare(new()
            {
                Seed = layer.Seed,
                Spacing = layer.Spacing,
                Models = layer.Models.Select(m => new GroundCoverModel(m.AssetId, m.Weight)).ToArray(),
            });
            var cells = (from z in Enumerable.Range(range.MinZ, range.MaxZ - range.MinZ + 1)
                from x in Enumerable.Range(range.MinX, range.MaxX - range.MinX + 1)
                let point = evaluator.Candidate(x, z)
                where point.WorldX >= area.MinX && point.WorldX < area.MaxX &&
                    point.WorldZ >= area.MinZ && point.WorldZ < area.MaxZ
                let u = MapFoliageSupport.RasterCoordinate(point.WorldX, layer.OriginX, layer.CellSize)
                let v = MapFoliageSupport.RasterCoordinate(point.WorldZ, layer.OriginZ, layer.CellSize)
                where u >= 0 && u <= layer.Width - 1 && v >= 0 && v <= layer.Depth - 1
                select ((int)MathF.Floor(point.WorldX), (int)MathF.Floor(point.WorldZ))).ToArray();
            var bounds = MapSpaceGeometry.Records(fixture.Scene.SurfaceView).OfType<MapPrismDomain>().SingleOrDefault()?.Footprint.Rects.Single();
            bool TouchesRoom((int X, int Z) cell) => bounds is { } r &&
                cell.X <= r.MaxX && cell.X + 1 >= r.MinX && cell.Z <= r.MaxZ && cell.Z + 1 >= r.MinZ;

            var warm = new MapFoliageEvaluationWork();
            var cold = new MapFoliageEvaluationWork { EveryCellForTests = true };
            Assert.Equal(Prepare(cold), Prepare(warm));
            Assert.NotEmpty(cells);
            Assert.Empty(warm.Neighbours);
            Assert.Equal(cells.Length, cold.Selections);
            Assert.Equal(cells.Count(TouchesRoom) + cells.Where(c => !TouchesRoom(c)).Distinct().Count(), warm.Selections);
            return warm.Selections;

            (string Render, string Upload) Prepare(MapFoliageEvaluationWork work)
            {
                var captured = MapFoliageGenerationContext.CaptureWindow(fixture.Scene.Source, fixture.Scene.Scope);
                Assert.Equal(MapFoliageStatus.Complete, captured.Status);
                using var observing = work.ObserveForTests();
                var admission = new MapSceneAdmission(new());
                using var active = admission.Enter();
                using var batch = NativeMapFoliage.Prepare(fixture.Scene, captured.Context!, fixture.Assets, fixture.Policy, fixture.Routing);
                Assert.Single(batch.GenerationKeys);
                Assert.NotEmpty(batch.GeneratedIdentities);
                return (batch.RenderDigest, batch.UploadKey(fixture.Stamp));
            }
        }
    }

    [Fact]
    [Trait("Issue", "2291")]
    public void NativeGeneration_ReusesSelectionsAndRoomCompilesAtBothDensities()
    {
        var sparse = Run(0.5f);
        var dense = Run(0.25f);
        Assert.True(dense.AskedPoints > sparse.AskedPoints);
        Assert.Equal(sparse.Neighbours.Count, dense.Neighbours.Count);
        Assert.Equal(sparse.PolygonCompiles, dense.PolygonCompiles);

        static MapFoliageEvaluationWork Run(float spacing)
        {
            using var fixture = new Fixture(roomSpacing: spacing);
            var observation = new MapFoliageEvaluationWork();
            using var scope = observation.ObserveForTests();
            using var batch = NativeMapFoliage.Prepare(fixture.Scene, fixture.Context, fixture.Assets, fixture.Policy, fixture.Routing);
            Assert.Single(batch.GenerationKeys);
            Assert.NotEmpty(batch.GeneratedIdentities);
            Assert.NotEmpty(observation.Neighbours);
            Assert.InRange(observation.Selections, 1, observation.AskedPoints + observation.Neighbours.Count);
            int rooms = MapSpaceGeometry.Records(fixture.Scene.SurfaceView).OfType<MapPrismDomain>().Count();
            Assert.InRange(observation.PolygonCompiles, 1, rooms);
            return observation;
        }
    }

    [Fact]
    public void NativeGeneration_RoomReuseFitsAtTheReleasedAdmissionBoundary()
    {
        using var fixture = new Fixture(roomSpacing: 1);
        long upper = new MapSceneLimits().MaxPreparedBytes;
        var baseline = Run(upper, cold: true);
        long lower = Math.Max(baseline.Peak, baseline.Faces * 2560) - 1;
        Assert.False(Fits(lower));
        while (upper - lower > 1)
        {
            long middle = lower + (upper - lower) / 2;
            if (Fits(middle)) upper = middle;
            else lower = middle;
        }
        baseline = Run(upper, cold: true);
        var optimized = Run(upper, cold: false);
        Assert.Equal(baseline.Identities, optimized.Identities);
        Assert.Equal(baseline.RenderDigest, optimized.RenderDigest);
        Assert.Equal((baseline.Workspace, baseline.Retained), (optimized.Workspace, optimized.Retained));

        bool Fits(long ceiling)
        {
            try { Run(ceiling, cold: true); return true; }
            catch (MapSceneCapacityException error) when (error.LimitName == nameof(MapSceneLimits.MaxPreparedBytes)) { return false; }
            catch (MapRenderAssetRefusal error) when (error.Status == MapRenderAssetStatus.CapacityExceeded) { return false; }
        }

        (long Peak, long Faces, long Workspace, long Retained, MapFoliageSampleKey[] Identities, string RenderDigest) Run(long ceiling, bool cold)
        {
            var captured = MapFoliageGenerationContext.CaptureWindow(fixture.Scene.Source, fixture.Scene.Scope);
            Assert.Equal(MapFoliageStatus.Complete, captured.Status);
            var context = captured.Context!;
            var observation = new MapFoliageEvaluationWork { EveryPrismForTests = cold, EveryNeighbourForTests = cold, EveryCellForTests = cold };
            using var observing = observation.ObserveForTests();
            var admission = new MapSceneAdmission(new(MaxPreparedBytes: ceiling));
            using var scope = admission.Enter();
            using var batch = NativeMapFoliage.Prepare(fixture.Scene, context, fixture.Assets, fixture.Policy, fixture.Routing);
            var generated = MapFoliageRenderCache.For(context).Get("cover", new(0, 0), new());
            return (admission.PeakBytes, generated.Work.Faces, admission.WorkspaceBytes, admission.RetainedBytes,
                batch.GeneratedIdentities.ToArray(), batch.RenderDigest);
        }
    }
}
