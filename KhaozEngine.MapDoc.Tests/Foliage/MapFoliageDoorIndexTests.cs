using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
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
