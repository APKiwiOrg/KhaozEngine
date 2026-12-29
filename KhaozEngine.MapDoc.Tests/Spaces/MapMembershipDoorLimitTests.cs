using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipDoorLimitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2436")]
    public void PreparingParentChainsDoesNotScanThePatchAtEachStep(bool strict)
    {
        using var fixture = NativeSceneFixtures.Create("empty");
        long shortChain = Steps(32);
        long longChain = Steps(64);
        Assert.InRange(longChain, 1, 5 * shortChain);

        long Steps(int parents)
        {
            var surfaces = MapOccupiedPartitionRefusalTests.Scene(1);
            var patch = surfaces.Patches.Values.Single();
            for (int i = 0; i < parents; i++)
            {
                var parent = i == 0 ? null : new MapRecordRef($"ancestor-{i - 1:D2}", patch.Key);
                patch.Records.Add(new MapSpaceDoc($"ancestor-{i:D2}", MapSpaceKind.Cave, parent, null, [], [], [], []));
            }
            int root = patch.Records.FindIndex(r => r.Id == "exterior");
            patch.Records[root] = ((MapSpaceDoc)patch.Records[root]) with { Parent = new($"ancestor-{parents - 1:D2}", patch.Key) };
            var scene = Scene(fixture, MapOccupiedPartitionRefusalTests.View(surfaces));
            long before = MapAcquiredFacts.ThreadRecordSteps;
            var result = MapRoofEvaluationBuffer.Prepare(scene, new MapSceneAdmission(new()), strict);
            using var owned = result.Buffer?.PreparationOwnership;
            Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
            return MapAcquiredFacts.ThreadRecordSteps - before;
        }
    }

    [Fact]
    [Trait("Issue", "2436")]
    public void PreparationPrismOwnerLookupsGrowWithTheWindow()
    {
        using var fixture = NativeSceneFixtures.Create("empty");
        long small = Measure(16);
        long large = Measure(32);
        Assert.InRange(large, 1, 3 * small);

        long Measure(int rooms)
        {
            var view = MapOccupiedPartitionRefusalTests.View(MapOccupiedPartitionRefusalTests.Scene(rooms));
            var scene = Scene(fixture, view);
            long before = MapMembershipPreparation.ThreadParentProbes;
            Assert.Equal(MapSceneStatus.CompleteForScope, MapMembershipPreparation.Measure(scene, out var demand, out _));
            Assert.Equal(rooms, demand.Prisms);
            Assert.Null(demand.QueryRefusal);
            return MapMembershipPreparation.ThreadParentProbes - before;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2417")]
    public void ColdRoomRecordVisitsDoNotGrowWithEveryPart(bool column)
    {
        var surfaces = MapOccupiedPartitionRefusalTests.Scene(1);
        var patch = surfaces.Patches.Values.Single();
        var footprint = patch.Records.OfType<MapSpaceFootprint>().Single();
        for (int i = 0; i < 48; i++)
        {
            patch.Records.Add(new MapSpaceDoc($"ancestor-{i:D2}", MapSpaceKind.Cave,
                i == 0 ? null : new($"ancestor-{i - 1:D2}", patch.Key), null, [], [], [], []));
            patch.Records.Add(footprint with { Id = $"floor-{i:D2}" });
        }
        int exterior = patch.Records.FindIndex(r => r.Id == "exterior");
        patch.Records[exterior] = ((MapSpaceDoc)patch.Records[exterior]) with { Parent = new("ancestor-47", patch.Key) };
        var view = MapOccupiedPartitionRefusalTests.View(surfaces);
        var at = new MapFramePoint(view.Scope.Frame, new(.5f, .5f, .5f));
        var cold = new MapSpaceMembership(view);
        long before = MapSpaceGeometry.ThreadRecordReads;
        var result = column ? cold.Column(at, out _) : cold.Query(at);
        Assert.Equal(MapMembershipStatus.Resolved, result.Status);
        Assert.InRange(MapSpaceGeometry.ThreadRecordReads - before, 1, view.Witness.Records.Count * 6L);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PointColumnAndPreparedQuestionShareThePartLimit(bool above)
    {
        int roots = above ? 65 : 64;
        var surfaces = MapOccupiedPartitionRefusalTests.Scene(63);
        var patch = surfaces.Patches.Values.Single();
        var parent = new MapRecordRef("exterior", patch.Key);
        for (int i = 0; i < patch.Records.Count; i++)
            patch.Records[i] = patch.Records[i] switch
            {
                MapPrismDomain prism => prism with { Parent = parent },
                MapSpaceDoc { Kind: MapSpaceKind.Room } space => space with { Parent = parent },
                var record => record
            };
        var footprint = patch.Records.OfType<MapSpaceFootprint>().Single();
        for (int i = 1; i < roots; i++) patch.Records.Add(footprint with { Id = $"footprint-{i:D2}" });
        var view = MapOccupiedPartitionRefusalTests.View(surfaces);
        using var fixture = NativeSceneFixtures.Create("empty");
        var preparation = MapRoofEvaluationBuffer.Prepare(Scene(fixture, view));
        var buffer = Assert.IsType<MapRoofEvaluationBuffer>(preparation.Buffer);
        var at = new MapFramePoint(view.Scope.Frame, new(.5f, .5f, .5f));
        buffer.Evaluate(at, MapRoofMode.Auto);
        var cold = new MapSpaceMembership(view);
        var point = cold.Query(at);
        var column = cold.Column(at, out var parts);

        if (above)
        {
            Assert.Equal(MapMembershipStatus.CapacityExceeded, buffer.Status);
            Assert.Equal(MapMembershipStatus.CapacityExceeded, point.Status);
            Assert.Equal(MapMembershipStatus.CapacityExceeded, column.Status);
            foreach (var observed in new[] { buffer.Finding, point.Finding, column.Finding })
                CheckFinding(observed, "MaxMembershipParts", MapMembershipWorkLimit.Parts);
            Assert.Empty(parts);
        }
        else
        {
            Assert.Equal(MapMembershipStatus.Ambiguous, point.Status);
            Assert.Equal(point.Status, buffer.Status);
            Assert.Equal(MapMembershipStatus.Resolved, column.Status);
            Assert.Equal(MapMembershipWorkLimit.Parts, parts.Count);
        }
    }

    [Fact]
    public void PreparedWindowAdmitsTheChildPathsUnderAliasedPrisms()
    {
        var surfaces = MapOccupiedPartitionRefusalTests.Scene(5);
        var patch = surfaces.Patches.Values.Single();
        int alias = patch.Records.FindIndex(record => record.Id == "room-1");
        int aliasPrism = patch.Records.FindIndex(record => record is MapPrismDomain prism && prism.Space.Id == "room-1");
        int child = patch.Records.FindIndex(record => record.Id == "room-2");
        int childPrism = patch.Records.FindIndex(record => record is MapPrismDomain prism && prism.Space.Id == "room-2");
        var exterior = new MapRecordRef("exterior", patch.Key);
        var owner = new MapRecordRef("room-0", patch.Key);
        patch.Records[alias] = ((MapSpaceDoc)patch.Records[alias]) with { Parent = exterior, AliasOf = owner };
        patch.Records[aliasPrism] = ((MapPrismDomain)patch.Records[aliasPrism]) with { Parent = exterior };
        patch.Records[child] = ((MapSpaceDoc)patch.Records[child]) with { Parent = owner };
        patch.Records[childPrism] = ((MapPrismDomain)patch.Records[childPrism]) with { Parent = owner };

        var view = MapOccupiedPartitionRefusalTests.View(surfaces);
        using var fixture = NativeSceneFixtures.Create("empty");
        var scene = Scene(fixture, view);
        var result = MapRoofEvaluationBuffer.Prepare(scene);
        Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
        var buffer = Assert.IsType<MapRoofEvaluationBuffer>(result.Buffer);
        using var owned = buffer.PreparationOwnership;
        var observer = new MapFramePoint(view.Scope.Frame, new(.5f, .5f, .5f));
        buffer.Evaluate(observer, MapRoofMode.Auto);
        Assert.Equal(MapMembershipStatus.Resolved, buffer.Status);
        Assert.Equal("room-4", buffer.SpaceId);
        Assert.Equal(9, buffer.ProducedPartsForTests);

        Assert.Equal(MapSceneStatus.CompleteForScope, MapMembershipPreparation.Measure(scene, out var demand, out _));
        Assert.Equal(12, demand.Parts);
    }

    [Fact]
    public void PreparationPublishesTheCellTestRefusal()
    {
        var surfaces = MapOccupiedPartitionRefusalTests.Scene(0);
        var floor = surfaces.Refs.Single();
        var patch = MixedResolutionFixtures.Patch(new(floor.Id, 0, 0), 64, 64, (_, _) => 0);
        surfaces.Patches[patch.Key] = patch;
        surfaces.Refs.Add(floor with { Id = "lattice", Frame = floor.Frame with { CellUnitMetres = new(512, 1) } });
        var space = new MapSpaceDoc("exterior", MapSpaceKind.Exterior, null, null, [], [], [], []);
        patch.Records.Add(space);
        var footprint = new MapSpaceFootprint("", new(space.Id, patch.Key), new("lattice", 0, 0), [0],
            new(MapBoundKind.SupportFloor, floor.Id, null), new(MapBoundKind.OpenTop, null, null));
        for (int i = 0; i <= MapMembershipWorkLimit.CellTests / (64 * 64); i++)
            patch.Records.Add(footprint with { Id = $"footprint-{i:D4}" });
        var view = MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(surfaces,
            new Dictionary<string, MapEffectiveTransform> { ["Surface:lattice"] = new(0, 0, -256, Math.PI / 4, 1) },
            new string('0', 64)));
        using var fixture = NativeSceneFixtures.Create("empty");
        var admitted = new MapSceneAdmission(new(MaxPreparedBytes: 256 * 1024 * 1024));
        var result = MapRoofEvaluationBuffer.Prepare(Scene(fixture, view), admitted);
        Assert.Equal(MapSceneStatus.CapacityExceeded, result.Status);
        Assert.Null(result.Buffer);
        CheckFinding(result.Finding, "MaxMembershipCellTests", MapMembershipWorkLimit.CellTests);
    }

    static void CheckFinding(MapDocumentFinding? observed, string budget, long limit)
    {
        var finding = Assert.IsType<MapDocumentFinding>(observed);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal(budget, finding.Budget);
        Assert.Equal(limit + 1, finding.ActualCount);
        Assert.Equal(limit, finding.Limit);
    }

    static MapScopedScene Scene(NativeSceneFixture fixture, MapScopedSurfaces view)
    {
        var scope = new MapSceneScope(view.Scope, new(-10, -10, -10, 10, 10, 10), MapSceneChannels.All);
        var original = NativeSceneFixtures.Open(fixture, false).Acquire(scope).Scene!;
        return new(original.Source, original.Scope, original.Witness, original.Product, view, null);
    }
}
