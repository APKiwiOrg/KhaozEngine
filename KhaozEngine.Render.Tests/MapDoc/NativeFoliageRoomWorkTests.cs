using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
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
        var sparse = Run(0.5f);
        var dense = Run(0.25f);
        int extra = dense.Selections - sparse.Selections;
        Assert.Equal(room, extra > 0);
        Assert.InRange(extra, 0, dense.AskedPoints - sparse.AskedPoints - 1);

        MapFoliageEvaluationWork Run(float spacing)
        {
            using var fixture = new Fixture(roomSpacing: spacing, cellWork: true, smallRoom: room);
            var warm = new MapFoliageEvaluationWork();
            var cold = new MapFoliageEvaluationWork { EveryCellForTests = true };
            Assert.Equal(Prepare(cold), Prepare(warm));
            Assert.True(warm.Selections < cold.Selections);
            return warm;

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
            Assert.InRange(observation.Selections, observation.AskedPoints, observation.AskedPoints + observation.Neighbours.Count);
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
        Assert.Equal((baseline.Workspace, baseline.Retained), (optimized.Workspace, optimized.Retained));

        bool Fits(long ceiling)
        {
            try { Run(ceiling, cold: true); return true; }
            catch (MapSceneCapacityException error) when (error.LimitName == nameof(MapSceneLimits.MaxPreparedBytes)) { return false; }
            catch (MapRenderAssetRefusal error) when (error.Status == MapRenderAssetStatus.CapacityExceeded) { return false; }
        }

        (long Peak, long Faces, long Workspace, long Retained, MapFoliageSampleKey[] Identities) Run(long ceiling, bool cold)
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
            return (admission.PeakBytes, generated.Work.Faces, admission.WorkspaceBytes, admission.RetainedBytes, batch.GeneratedIdentities.ToArray());
        }
    }
}
