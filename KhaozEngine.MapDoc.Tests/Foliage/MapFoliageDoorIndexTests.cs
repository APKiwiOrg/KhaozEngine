using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliageDoorIndexTests
{
    const float X = 0.5f, Z = -0.5f;
    static readonly MapFoliageRect Footprint = new(-32, -32, 32, 32);

    [Fact]
    public void DistantRuleDoorsDoNotReachCandidateEvaluation()
    {
        var fixture = FoliageFixtures.Clearance("door");
        var support = MapFoliageClearanceTests.Prepare(fixture).Support;
        var point = support.Sample(X, Z);
        Assert.Equal(MapFoliageReason.Accepted, point.Reason);
        const int doors = 64, candidates = 8;
        var wide = new MapFoliageRect(-128, -128, 128, 128);
        var entries = Enumerable.Range(0, doors).Select(i => Door(point.SupportOwnerId!, 64 + i * 0.125f, Z,
            footprint: wide)).ToArray();
        var exact = Evaluate(exact: true);
        var indexed = Evaluate(exact: false);
        Assert.Equal(doors * candidates, exact.Work);
        Assert.Equal(0, indexed.Work);
        Assert.Equal(exact.Answers, indexed.Answers);

        (long Work, MapFoliageSurfacePoint[] Answers) Evaluate(bool exact)
        {
            var work = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact };
            using var observing = work.ObserveForTests();
            var clearance = Clearance(fixture, support, entries);
            var results = Enumerable.Range(0, candidates).Select(i => clearance.Evaluate(point, X + i / 32f, Z)).ToArray();
            Assert.All(results, result => Assert.Equal(MapFoliageReason.Accepted, result.Reason));
            return (work.DoorCandidates, results);
        }
    }

    [Fact]
    public void RepeatedDoorBindingsShareOnlyTheAnswerAtTheCurrentPoint()
    {
        var fixture = FoliageFixtures.Clearance("door");
        var support = MapFoliageClearanceTests.Prepare(fixture).Support;
        var point = support.Sample(X, Z);
        Assert.Equal(MapFoliageReason.Accepted, point.Reason);
        var owner = point.SupportOwnerId!;
        var entries = Enumerable.Range(0, 8).Select(i => Door(owner, X + 4 + i, Z,
            new(MapSupportBindingKind.Surface, owner, null, null, null, null))).ToArray();
        var exact = Evaluate(exact: true);
        var kept = Evaluate(exact: false);
        Assert.Equal(16, exact.TargetQuestions);
        Assert.Equal(2, kept.TargetQuestions);
        Assert.Equal(exact.Answers, kept.Answers);
        Assert.All(kept.Answers, answer => Assert.Equal(MapFoliageReason.Accepted, answer.Reason));

        (int TargetQuestions, MapFoliageSurfacePoint[] Answers) Evaluate(bool exact)
        {
            var work = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact };
            using var observing = work.ObserveForTests();
            var clearance = Clearance(fixture, support, entries);
            MapFoliageSurfacePoint[] answers = [clearance.Evaluate(point, X, Z), clearance.Evaluate(point, X + 0.125f, Z)];
            return (work.TargetQuestions, answers);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoorWorkStopsAtTheFirstBlockingHit(bool exact)
    {
        var fixture = FoliageFixtures.Clearance("door");
        var support = MapFoliageClearanceTests.Prepare(fixture).Support;
        var point = support.Sample(X, Z);
        var owner = point.SupportOwnerId!;
        var binding = new MapSupportBinding(MapSupportBindingKind.Surface, owner, null, null, null, null);
        var entries = Enumerable.Repeat(Door(owner, X + 96, Z, binding), 64)
            .Concat([Door(owner, X, Z), Door(owner, X, Z, binding)]).ToArray();
        using var observation = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact }.ObserveForTests();
        var clearance = Clearance(fixture, support, entries);
        var work = new MapFoliageClearanceWork(3);
        Assert.Equal(MapFoliageReason.Door, clearance.Evaluate(point, X, Z, work).Reason);
        Assert.Equal(3, work.Used);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => clearance.Evaluate(point, X, Z, new(2)));
        Assert.Equal(new MapSceneCapacity(MapFoliageClearanceWork.Name, 3, 2), refusal.Capacity);
    }

    [Fact]
    public void MaskWorkStopsAtTheFirstBlockingHit()
    {
        var fixture = FoliageFixtures.Clearance("solid");
        var support = MapFoliageClearanceTests.Prepare(fixture).Support;
        var point = support.Sample(X, Z);
        var owner = point.SupportOwnerId!;
        MapPreparedFoliageClearance.Entry Solid(float x) => new(owner, new(x, 0, Z, 0, 1),
            MapFoliageClearanceKind.Solid, new(-1, -1, 1, 1), null, 0);
        var entries = Enumerable.Repeat(Solid(X + 64), 64).Concat([Solid(X), Solid(X)]).ToArray();
        var clearance = Clearance(fixture, support, entries);
        var work = new MapFoliageClearanceWork(3);
        Assert.Equal(MapFoliageReason.Solid, clearance.Evaluate(point, X, Z, work).Reason);
        Assert.Equal(3, work.Used);
        var coldSupport = MapFoliageClearanceTests.Prepare(fixture).Support;
        var cold = Clearance(fixture, coldSupport, entries);
        var coldPoint = coldSupport.Sample(X, Z);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => cold.Evaluate(coldPoint, X, Z, new(2)));
        Assert.Equal(new MapSceneCapacity(MapFoliageClearanceWork.Name, 3, 2), refusal.Capacity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TargetDoorOutsideItsRadiusCanRefuseBeforeANearbyRuleDoor(bool exact)
    {
        var fixture = FoliageFixtures.Clearance("door");
        var support = MapFoliageClearanceTests.Prepare(fixture).Support;
        var point = support.Sample(X, Z);
        Assert.Equal(MapFoliageReason.Accepted, point.Reason);
        var target = Door(point.SupportOwnerId!, X + 4, Z, new(MapSupportBindingKind.Space, null, "absent", 1, 1, 1));
        var rule = Door(point.SupportOwnerId!, X, Z);
        using var observation = new MapFoliageEvaluationWork { EveryNeighbourForTests = exact }.ObserveForTests();
        var refused = Clearance(fixture, support, [target, rule]).Evaluate(point, X, Z);
        Assert.Equal((MapFoliageStatus.Unavailable, MapFoliageReason.Refused), (refused.Status, refused.Reason));
        Assert.Equal(MapFoliageReason.Door, Clearance(fixture, support, [rule, target]).Evaluate(point, X, Z).Reason);

        var wideRule = Door(point.SupportOwnerId!, X, Z, footprint: new(-128, -128, 128, 128));
        var narrowerFirst = Clearance(fixture, support, [wideRule, target]).Evaluate(point, X, Z);
        Assert.Equal((MapFoliageStatus.Unavailable, MapFoliageReason.Refused), (narrowerFirst.Status, narrowerFirst.Reason));
    }

    static MapPreparedFoliageClearance.Entry Door(string owner, float x, float z, MapSupportBinding? target = null,
        MapFoliageRect? footprint = null) => new(owner, new MapEffectiveTransform(x, 0, z, 0, 1),
            MapFoliageClearanceKind.Door, footprint ?? Footprint, target, 0.75f);

    static MapPreparedFoliageClearance Clearance(FoliageFixture fixture, MapPreparedFoliageSupport support,
        MapPreparedFoliageClearance.Entry[] entries) =>
        new(fixture.Document.Foliage!.Layers.Single(), support, MapFoliageStatus.Complete, null, support.Work, [],
            entries, new Dictionary<string, int>());
}
