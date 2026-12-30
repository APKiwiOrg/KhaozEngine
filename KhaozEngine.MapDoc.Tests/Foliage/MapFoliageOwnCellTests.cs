using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.Tests.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

[Collection("AllocSensitive")]
public sealed class MapFoliageOwnCellTests
{
    [Fact]
    public void TargetSelections_GrowWithCellsAndMasks()
    {
        const int masks = 8;
        var fixture = FoliageFixtures.WithClearance(FoliageFixtures.Clearance("solid"), layer =>
            FoliageFixtures.ClearanceLayer(layer, rules: [], edge: 0, masks: Enumerable.Range(0, masks).Select(i =>
                new MapFoliageMask($"mask-{i}", FoliageFixtures.Owner("prop"), FoliageFixtures.Surface("roof-seat"),
                    MapFoliageClearanceKind.Solid, new(0, -1, 2, 0))).ToArray()));
        var prepared = MapFoliageClearanceTests.Prepare(fixture);
        (float X, float Z)[] points = [(0.25f, -0.25f), (1.25f, -0.25f), (0.75f, -0.25f), (1.75f, -0.25f),
            (0.25f, -0.75f), (1.25f, -0.75f), (0.75f, -0.75f), (1.75f, -0.75f)];
        var samples = points.Select(p => prepared.Support.Sample(p.X, p.Z)).ToArray();
        var admission = new MapSceneAdmission(new(MaxPreparedFaces: 0, MaxPatchScopes: 0, MaxSelectedResources: 0));
        using var active = admission.Enter();
        var exact = Evaluate(every: true, points.Length * masks);
        Assert.All(exact, result => Assert.Equal((MapFoliageStatus.Complete, MapFoliageReason.Accepted), (result.Status, result.Reason)));
        Assert.Equal(exact, Evaluate(every: false, 2 * masks));
        Assert.Equal((0L, 0, 0L, 0), admission.PreparedInventory);

        MapFoliageSurfacePoint[] Evaluate(bool every, int selections)
        {
            var work = new MapFoliageEvaluationWork { EveryNeighbourForTests = every };
            using var observation = work.ObserveForTests();
            var answers = points.Select((p, i) => prepared.Evaluate(samples[i], p.X, p.Z)).ToArray();
            Assert.Equal(selections, work.Selections);
            return answers;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnCellTarget_RefusesUnderTighterPreparationAdmission(bool exact)
    {
        var prepared = MapFoliageClearanceTests.Prepare(Mask(inRoom: true));
        const float x = 0.5f, z = -0.5f;
        var point = prepared.Support.Sample(x, z);
        var admission = new MapSceneAdmission(new(MaxPreparedFaces: 0, MaxPatchScopes: 0, MaxSelectedResources: 0));
        using var active = admission.Enter();
        var work = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact };
        using var observation = work.ObserveForTests();
        for (int candidate = 0; candidate < 32; candidate++)
        {
            var answer = prepared.Evaluate(point, x, z);
            Assert.Equal((MapFoliageStatus.Complete, MapFoliageReason.Solid), (answer.Status, answer.Reason));
        }
        Assert.Equal(exact ? 32 : 1, work.Selections);
        Assert.Equal((0L, 0, 0L), (admission.PreparedFaces, admission.PatchScopes, admission.PayloadReads));
        Assert.Equal(0, admission.WorkspaceBytes);

        using var pressure = admission.Workspace();
        pressure.Reserve(admission.RemainingPreparedBytes);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => prepared.Evaluate(point, x, z));
        Assert.Equal((nameof(MapSceneLimits.MaxPreparedBytes), admission.PeakBytes + 8192, admission.PeakBytes),
            (refusal.LimitName, (long)refusal.Requested, refusal.Allowance));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnCellTarget_RequiresMoreWorkspaceAfterMembershipEviction(bool exact)
    {
        var context = FoliageFixtures.Context(Mask(inRoom: false));
        var admission = new MapSceneAdmission(new());
        using var active = admission.Enter();
        using var membership = MapPreparedFoliageMembership.Begin();
        var prepared = MapFoliageClearance.Prepare(context, context.Foliage!.Layers.Single(), new(0, 0), new(), membership);
        Assert.Equal(MapFoliageStatus.Complete, prepared.Status);

        const float x = 0.5f, z = -0.5f;
        var point = prepared.Support.Sample(x, z);
        var work = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact };
        using var observation = work.ObserveForTests();
        var initial = prepared.Evaluate(point, x, z);
        Assert.Equal((MapFoliageStatus.Complete, MapFoliageReason.Solid), (initial.Status, initial.Reason));
        Assert.Equal(initial, prepared.Evaluate(point, x, z));
        Assert.Equal(exact ? 2 : 1, work.Selections);

        using var pressure = admission.Workspace();
        pressure.Reserve(admission.RemainingPreparedBytes);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => prepared.Evaluate(point, x, z));
        Assert.Equal((nameof(MapSceneLimits.MaxPreparedBytes), admission.PeakBytes + 8192, admission.PeakBytes),
            (refusal.LimitName, (long)refusal.Requested, refusal.Allowance));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnCellAnswer_DoesNotCarryWorkspaceAcrossAdmissions(bool exact)
    {
        var prepared = MapFoliageClearanceTests.Prepare(Mask(inRoom: true));
        const float x = 0.5f, z = -0.5f;
        var point = prepared.Support.Sample(x, z);
        Assert.Equal(MapFoliageReason.Solid, prepared.Evaluate(point, x, z).Reason);
        var admission = new MapSceneAdmission(new());
        using var active = admission.Enter();
        using var pressure = admission.Workspace();
        long allowance = admission.RemainingPreparedBytes;
        pressure.Reserve(allowance);
        using var evaluation = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact }.ObserveForTests();

        var refusal = Assert.Throws<MapSceneCapacityException>(() => prepared.Evaluate(point, x, z));
        Assert.Equal((nameof(MapSceneLimits.MaxPreparedBytes), (decimal)allowance + 8192, allowance),
            (refusal.LimitName, refusal.Requested, refusal.Allowance));
    }

    [Fact]
    public void OwnCellAnswer_PreservesAcquisitionWorkspaceHighWater()
    {
        const long reservedBytes = 100_000;
        var prepared = MapFoliageClearanceTests.Prepare(Mask(inRoom: true));
        const float x = 0.5f, z = -0.5f;
        var point = prepared.Support.Sample(x, z);

        long exact = MeasureHighWater(exact: true);
        Assert.True(exact > reservedBytes);
        Assert.Equal(exact, MeasureHighWater(exact: false));

        long MeasureHighWater(bool exact)
        {
            var admission = new MapSceneAdmission(new());
            using var active = admission.Enter();
            using var evaluation = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact }.ObserveForTests();
            var initial = prepared.Evaluate(point, x, z);
            Assert.Equal(MapFoliageReason.Solid, initial.Reason);
            var diagnostics = admission.ObserveAcquisition();
            using var stage = diagnostics.Enter(MapAcquisitionStage.FoliageSeat);
            using var pressure = admission.Workspace();
            pressure.Reserve(reservedBytes);

            Assert.Equal(initial, prepared.Evaluate(point, x, z));
            return diagnostics.Stages[MapAcquisitionStage.FoliageSeat].WorkspaceHighWater;
        }
    }

    [Fact]
    public void DemandObserver_SeesEveryCandidateInAWarmCell()
    {
        var prepared = MapFoliageClearanceTests.Prepare(Mask(inRoom: true));
        const int candidates = 8;
        const float x = 0.5f, z = -0.5f;
        var point = prepared.Support.Sample(x, z);
        var admission = new MapSceneAdmission(new());
        using var active = admission.Enter();
        var initial = prepared.Evaluate(point, x, z);
        Assert.Equal(MapFoliageReason.Solid, initial.Reason);

        var exact = Demands(exact: true);
        Assert.True(exact.Count(d => d.LimitName == nameof(MapSceneLimits.MaxPreparedBytes)) >= candidates);
        Assert.Equal(exact, Demands(exact: false));

        CapacityDemand[] Demands(bool exact)
        {
            using var evaluation = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact }.ObserveForTests();
            var demands = new List<CapacityDemand>();
            using var observer = CapacityDemandDiagnostics.Observe(demands.Add);
            for (int i = 0; i < candidates; i++)
                Assert.Equal(initial, prepared.Evaluate(point, x, z));
            Assert.Equal(candidates, demands.Where(d => d.LimitName == MapFoliageClearanceWork.Name)
                .Select(d => (d.AdmissionId, d.AllowanceId)).Distinct().Count());
            return demands.Select(d =>
            {
                var row = d with { OperationId = 0, ParentOperationId = 0, RootOperationId = 0 };
                return d.LimitName == MapFoliageClearanceWork.Name ? row with { AdmissionId = 0, AllowanceId = 0 } : row;
            }).ToArray();
        }
    }

    [Fact]
    public void OwnCellAnswer_UsesTheOccupiedSpaceOfTheSample()
    {
        var fixture = FoliageFixtures.WithClearance(FoliageFixtures.NestedClearance(splitCell: true), layer =>
            FoliageFixtures.ClearanceLayer(layer, rules: [], edge: 0,
                masks: [new("clearing", FoliageFixtures.Owner("prop"), FoliageFixtures.Surface("roof-seat"),
                    MapFoliageClearanceKind.Solid, new(-1, -1, 1, 1))]));
        var prepared = MapFoliageClearanceTests.Prepare(fixture);
        var inside = prepared.Support.Sample(0.25f, -0.25f);
        var outside = prepared.Support.Sample(0.75f, -0.75f);
        Assert.Equal(inside.SupportOwnerId, outside.SupportOwnerId);
        Assert.NotEqual(inside.OccupiedSpaceId, outside.OccupiedSpaceId);
        Assert.Equal(MapFoliageReason.Indoor, prepared.Evaluate(inside, 0.25f, -0.25f).Reason);
        Assert.Equal(MapFoliageReason.Accepted, prepared.Evaluate(outside, 0.75f, -0.75f).Reason);
    }

    static FoliageFixture Mask(bool inRoom) =>
        FoliageFixtures.WithClearance(FoliageFixtures.NestedClearance(), layer =>
            FoliageFixtures.ClearanceLayer(layer, rules: [], indoors: false, edge: 0,
                masks: [new("clearing", FoliageFixtures.Owner("prop"), inRoom ? layer.Support : FoliageFixtures.Surface("floor-1"),
                    MapFoliageClearanceKind.Solid, new(-0.5f, -0.5f, 0.5f, 0.5f))]));
}
