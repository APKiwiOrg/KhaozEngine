using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

[Collection("AllocSensitive")]
public sealed class MapFoliageCellDecisionTests
{
    static readonly MapFoliageChunkKey First = new(0, 0);

    [Theory]
    [MemberData(nameof(MapFoliageReferenceTests.Cases), MemberType = typeof(MapFoliageReferenceTests))]
    public void EveryCandidateAndBatchAgreesWithPointSelection(string name) =>
        MapFoliagePreparedAnswers.Compare(MapFoliageReferenceCases.All[name](), new() { EveryCellForTests = true });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [Trait("Issue", "2291")]
    public void Generate_SelectsOncePerSimpleCellAndPerPointInTouchedRoomCells(bool room, bool bySpace)
    {
        int sparse = Run(0.5f);
        int dense = Run(0.25f);
        Assert.Equal(room, dense > sparse);

        int Run(float spacing)
        {
            var plants = MapFoliageReferenceCases.CellWorkCase(spacing, room, bySpace);
            var cold = new MapFoliageEvaluationWork { EveryCellForTests = true };
            var warm = new MapFoliageEvaluationWork();
            var context = plants.Capture();
            var rows = new List<MapFoliageDecision>();
            MapFoliageSampleBatch exact;
            MapFoliageSampleBatch actual;
            using (cold.ObserveForTests()) exact = MapFoliageDistribution.Generate(context, plants.Layer, First);
            using (warm.ObserveForTests()) actual = MapFoliageDistribution.Generate(context, plants.Layer, First, observe: rows.Add);
            Assert.Equal(MapFoliageStatus.Complete, actual.Status);
            Assert.Equal(exact.DependencyDigest, actual.DependencyDigest);
            Assert.Equal(exact.Samples.Select(s => s.Key), actual.Samples.Select(s => s.Key));

            var cells = rows.Where(r => r.Surface?.Face is not null)
                .Select(r => ((int)MathF.Floor(r.Distribution.Candidate.WorldX),
                (int)MathF.Floor(r.Distribution.Candidate.WorldZ))).ToArray();
            Assert.Equal(cold.Selections, cells.Length);
            bool TouchesRoom((int X, int Z) cell) => room && cell.X is >= 18 and <= 20 && cell.Z is >= 18 and <= 20;
            Assert.Equal(cells.Count(TouchesRoom) + cells.Where(c => !TouchesRoom(c)).Distinct().Count(), warm.Selections);
            Assert.True(warm.Selections < cold.Selections);
            return warm.Selections;
        }
    }

    [Theory]
    [InlineData("chunk-border", 8f, 8f)]
    [InlineData("negative-coordinates", -1f, -1f)]
    [InlineData("room-wall-line", 2.5f, 3f)]
    [InlineData("portal-line", 3.5f, 3f)]
    [InlineData("opening-and-link", 3f, 5f)]
    [InlineData("seam-line", 2f, 4f)]
    [InlineData("far-from-origin", 32000.5f, -31999.5f)]
    [InlineData("tiny-coordinates", 0f, 1f)]
    public void PreparedSample_MatchesAtLinesCornersAndAdjacentFloats(string name, float x, float z)
    {
        var plants = MapFoliageReferenceCases.All[name]();
        var context = plants.Capture();
        var layer = MapFoliageDistribution.Layer(context, plants.Layer);
        var supports = new Dictionary<MapFoliageChunkKey, MapPreparedFoliageSupport>();
        foreach (float px in Adjacent(x))
        foreach (float pz in Adjacent(z))
        {
            var key = new MapFoliageChunkKey(MapFoliageDistribution.ChunkIndex(layer, px, true),
                MapFoliageDistribution.ChunkIndex(layer, pz, false));
            if (!supports.TryGetValue(key, out var support))
                supports.Add(key, support = MapFoliageSupport.Prepare(context, layer, key, new()));
            var warm = support.Sample(px, pz);
            using var exact = new MapFoliageEvaluationWork { EveryCellForTests = true }.ObserveForTests();
            Assert.Equal(PointBits(support.Sample(px, pz)), PointBits(warm));
        }
    }

    [Fact]
    public void SearchBandCrossesAUnitCell_TheLowEndCannotSupportTheHighEnd()
    {
        var support = Prepare(MapFoliageReferenceCases.CellBandCase());
        var observed = new MapFoliageEvaluationWork();
        using var observing = observed.ObserveForTests();
        Assert.Equal(MapFoliageStatus.Complete, support.Sample(16.125f, 16.75f).Status);
        Assert.Equal(MapFoliageStatus.MissingSupport, support.Sample(16.75f, 16.75f).Status);
        Assert.Equal(2, observed.Selections);
    }

    [Theory]
    [InlineData("opening")]
    [InlineData("portal")]
    [InlineData("second-floor")]
    public void AdditionalTopologyRequiresPointSelection(string feature)
    {
        var support = Prepare(MapFoliageReferenceCases.CellTopologyCase(feature));
        var observed = new MapFoliageEvaluationWork();
        using var observing = observed.ObserveForTests();
        Assert.Equal(MapFoliageStatus.Complete, support.Sample(17.25f, 17.25f).Status);
        Assert.Equal(MapFoliageStatus.Complete, support.Sample(17.75f, 17.75f).Status);
        Assert.Equal(2, observed.Selections);
    }

    [Fact]
    public void ARepresentablePointCanOverflowTheHeightAfterAnotherPointInTheCellSucceeds()
    {
        var support = Prepare(MapFoliageReferenceCases.CellNumericCase());
        // On this unit cell y = 1 + x / 100. A binary32 x of 2^-61 fits, but its exact height does not.
        Assert.Equal(MapFoliageStatus.Complete, support.Sample(0.25f, 1.25f).Status);
        Assert.Equal(MapFoliageStatus.NotRepresentable, support.Sample(MathF.ScaleB(1, -61), 1.25f).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLastPointOfAChunkCannotAdmitTheRestOfItsCell(bool acquiredScope)
    {
        var observed = new MapFoliageEvaluationWork();
        using var observing = observed.ObserveForTests();
        var plants = MapFoliageReferenceCases.CellWorkCase(0.5f, room: false);
        if (acquiredScope)
        {
            var context = plants.Capture();
            var layer = MapFoliageDistribution.Layer(context, plants.Layer);
            var scope = new MapSurfaceScope(WorldFrame.Origin, new(16, 16), new(18.5f, 24), null, null, [MapSurfaceRole.SupportFloor], null, new());
            var view = context.Acquire(scope);
            var builder = new MapFoliageSupportBuilder(view, context.PaintFor(scope), view.Surfaces, layer, First, new(), null);
            MapExactXz min = new(new(16, 1), new(16, 1)), max = new(new(24, 1), new(24, 1));
            var grid = builder.GridForTests(view.Surfaces.Single(s => s.Id == layer.Support.SurfaceId), min, max);
            var candidates = MapFoliageCandidateSupport.Create(view, MapSupportPreparation.Prepare(view), [grid], layer.Support,
                min, max, int.MaxValue, out _, reuseCells: true);
            Assert.Equal(MapFoliageStatus.Complete, Occupied(MathF.BitDecrement(18.5f)));
            Assert.Equal(MapFoliageStatus.Complete, Occupied(18.5f));
            Assert.Equal(MapFoliageStatus.Unavailable, Occupied(MathF.BitIncrement(18.5f)));
            Assert.Equal(3, observed.Selections);
            return;

            MapFoliageStatus Occupied(float x) => candidates.Occupied(new(MapExactValue.FromSingle(x), new(17, 1)), 0).Status;
        }

        var support = Prepare(plants);
        foreach (float z in new[] { 17.25f, 17.75f })
        {
            var actual = support.Sample(support.Bounds.MaxX, z);
            using var exact = new MapFoliageEvaluationWork { EveryCellForTests = true }.ObserveForTests();
            Assert.Equal(PointBits(support.Sample(support.Bounds.MaxX, z)), PointBits(actual));
        }
        Assert.Equal(2, observed.Selections);
    }

    [Fact]
    public void CapacityObserverStillSeesPointDemandAfterAReusableCellHasBeenSampled()
    {
        var support = Prepare(MapFoliageReferenceCases.CellWorkCase(0.5f, room: false));
        var observed = new MapFoliageEvaluationWork();
        using var observing = observed.ObserveForTests();
        var warm = support.Sample(17.5f, 17.5f);
        Assert.Equal(1, observed.Selections);
        Assert.Equal(PointBits(warm), PointBits(support.Sample(17.5f, 17.5f)));
        Assert.Equal(1, observed.Selections);

        var demands = new List<CapacityDemand>();
        using var capacity = CapacityDemandDiagnostics.Observe(demands.Add);
        Assert.Equal(PointBits(warm), PointBits(support.Sample(17.5f, 17.5f)));
        Assert.Equal(2, observed.Selections);
        Assert.Contains(demands, d => d.LimitName == "MaxSupportIntersections" && d.Requested == 1);
    }

    [Fact]
    public void RequiredWorkspaceEvictsAReusableCellAndRestoresPointSelection()
    {
        var plants = MapFoliageReferenceCases.CellWorkCase(0.5f, room: false);
        var context = plants.Capture();
        var admission = new MapSceneAdmission(new());
        using var active = admission.Enter();
        using var preparing = admission.BeginPreparation();
        using var membership = MapPreparedFoliageMembership.Begin();
        var support = MapFoliageSupport.Prepare(context, MapFoliageDistribution.Layer(context, plants.Layer), First, new(), membership);
        var observed = new MapFoliageEvaluationWork();
        using var observing = observed.ObserveForTests();
        var point = support.Sample(17.5f, 17.5f);
        Assert.Equal(PointBits(point), PointBits(support.Sample(17.5f, 17.5f)));
        Assert.Equal(1, observed.Selections);

        long before = admission.WorkspaceBytes;
        using (var scratch = admission.Workspace()) scratch.Reserve(admission.RemainingPreparedBytes);
        Assert.True(admission.WorkspaceBytes < before);
        Assert.Equal(PointBits(point), PointBits(support.Sample(17.5f, 17.5f)));
        Assert.Equal(2, observed.Selections);
    }

    static MapPreparedFoliageSupport Prepare(PlantCase plants)
    {
        var context = plants.Capture();
        return MapFoliageSupport.Prepare(context, MapFoliageDistribution.Layer(context, plants.Layer), First, new());
    }

    static float[] Adjacent(float value) => value == 0f
        ? [-MathF.ScaleB(1, -70), -MathF.ScaleB(1, -37), 0f, MathF.ScaleB(1, -37), MathF.ScaleB(1, -70)]
        : [MathF.BitDecrement(value), value, MathF.BitIncrement(value)];

    static object PointBits(MapFoliageSurfacePoint p) => new
    {
        p.Status, p.Reason, p.SupportOwnerId, p.OccupiedSpaceId, p.Face, p.VisibleMaterial,
        Height = BitConverter.SingleToInt32Bits(p.Height), Density = BitConverter.SingleToInt32Bits(p.Density),
        X = BitConverter.SingleToInt32Bits(p.Normal.X), Y = BitConverter.SingleToInt32Bits(p.Normal.Y),
        Z = BitConverter.SingleToInt32Bits(p.Normal.Z),
    };
}
