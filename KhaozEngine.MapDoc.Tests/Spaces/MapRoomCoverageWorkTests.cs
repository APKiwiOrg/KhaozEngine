using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Spaces;

[Collection("AllocSensitive")]
public sealed class MapRoomCoverageWorkTests
{
    [Theory]
    [InlineData("MaxPrismFragmentWork", 1_048_587, 1_048_576)]
    [InlineData("MaxOccupiedClipWork", 1_048_734, 1_048_576)]
    [InlineData("MaxPrismPeerChecks", 262_145, 262_144)]
    public void StrictRoofsAndAuthoringReportTheWholeCoverageAllowance(string budget, long requested, long allowance)
    {
        using var fixture = NativeSceneFixtures.Create("empty");
        int size = budget == "MaxPrismFragmentWork" ? 64 : 1;
        var set = Floor(size, out var floor, out var exterior);
        switch (budget)
        {
            case "MaxPrismFragmentWork":
                for (int i = 0; i < 3; i++)
                    AddRoom(floor, i, exterior, new(set.Refs[0].Frame, [new(0, 0, size, size)], []), 1 + i * 2, 2 + i * 2);
                break;
            case "MaxOccupiedClipWork":
                var outline = Parabola(set.Refs[0].Frame, radius: 365, bottom: 262_144, top: 1_310_720);
                AddRoom(floor, 0, exterior, outline, 1, 2);
                AddRoom(floor, 1, exterior, outline, 3, 4);
                break;
            case "MaxPrismPeerChecks":
                AddRoom(floor, 0, exterior, new(set.Refs[0].Frame, [new(0, 0, 1, 1)], []), 1, 2);
                var footprint = floor.Records.OfType<MapSpaceFootprint>().Single();
                for (int i = 1; i < 190; i++)
                    floor.Records.Add(footprint with { Id = FormattableString.Invariant($"footprint-{i:D3}") });
                break;
        }
        var surface = set.Refs[0];
        set.Refs[0] = surface with
        {
            SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface,
                [KeyValuePair.Create(floor.Key, MapSurfaceSemantics.PatchDigest(floor))]),
        };
        fixture.Document.Surfaces = set;
        fixture.Document.BuildingIntent = new(1, [], [], [], []) { Storeys = [new(1, "storey", "Storey", null)] };
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(0, 0), new(size, size), null, null,
            [MapSurfaceRole.SupportFloor], null, new()), new(0, -1, 0, size, 8, size), MapSceneChannels.Rooms);
        var scene = Assert.IsType<MapScopedScene>(NativeSceneFixtures.Open(fixture, false).Acquire(scope).Scene);
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 128 * 1024 * 1024));

        int clipCounters = 0;
        MapRoofEvaluationBufferResult roofs;
        using (budget == "MaxOccupiedClipWork" ? CapacityDemandDiagnostics.Observe(ObserveClipWork) : null)
            roofs = MapRoofEvaluationBuffer.Prepare(scene, admission, requireCompletePolicy: true);
        if (budget == "MaxOccupiedClipWork") Assert.Equal(1, clipCounters);
        Assert.Equal(MapSceneStatus.CapacityExceeded, roofs.Status);
        Assert.Null(roofs.Buffer);
        Assert.Equal(new MapSceneCapacity(budget, requested, allowance), roofs.Capacity);
        AssertWork(Assert.IsType<MapDocumentFinding>(roofs.Finding), budget, requested, allowance);
        Assert.Equal(0, admission.RetainedBytes);

        var authoring = MapSpaceCoverageValidator.ValidateFindings(MapOccupiedPartitionRefusalTests.View(set));
        AssertWork(Assert.Single(authoring, finding => finding.Budget == budget), budget, requested, allowance);

        void ObserveClipWork(CapacityDemand demand)
        {
            if (demand.LimitName == "MaxOccupiedClipWork" && demand.CurrentDemand == 0) clipCounters++;
        }
    }

    [Fact]
    public void OccupiedWaterReportsLongCutCapacityFromItsPartition()
    {
        var set = Floor(1, out var floor, out var exterior);
        var frame = set.Refs[0].Frame;
        var room = AddRoom(floor, 0, exterior, Parabola(frame, 512, 262_144, 1_310_720), -1, 1);
        AddRoom(floor, 1, room, Parabola(frame, 504, 327_680, 1_245_184), -0.5f, 0.5f);
        Array.Fill(floor.Heights, -200);
        var water = new MapWaterSet();
        water.Media.Add(new("water", MapWaterMediumKind.Water, 0.75f));
        water.Bodies.Add(new("pool", 0, "water", "surface", new(frame, [new(0, 0, 1, 1)], []), [exterior]));

        var result = Assert.Single(MapWaterCompiler.Compile(MapOccupiedPartitionRefusalTests.View(set), water));

        Assert.Equal(MapWaterCompileStatus.CapacityExceeded, result.Status);
        const long allowance = 1_048_576, requested = 1_048_827;
        Assert.Equal(new MapSceneCapacity("MaxOccupiedClipWork", requested, allowance), result.Capacity);
        AssertWork(Assert.IsType<MapDocumentFinding>(result.Finding), "MaxOccupiedClipWork", requested, allowance);
    }

    static void AssertWork(MapDocumentFinding finding, string budget, long requested, long allowance)
    {
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal(budget, finding.Budget);
        Assert.Equal(requested, finding.ActualCount);
        Assert.Equal(allowance, finding.Limit);
    }

    static MapSurfaceSet Floor(int size, out MapSurfacePatch floor, out MapRecordRef exterior)
    {
        var set = new MapSurfaceSet();
        var surface = MixedResolutionFixtures.Surface("floor", 1, MapSurfaceRole.SupportFloor);
        floor = MixedResolutionFixtures.Patch(new("floor", 0, 0), size, size, (_, _) => 0);
        set.Refs.Add(surface);
        set.Patches.Add(floor.Key, floor);
        exterior = new("exterior", floor.Key);
        floor.Records.Add(new MapSpaceDoc(exterior.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        int[] cells = Enumerable.Range(0, size * size).Select(i => 64 * (i / size) + i % size).ToArray();
        floor.Records.Add(new MapSpaceFootprint("footprint", exterior, floor.Key, cells,
            new(MapBoundKind.SupportFloor, surface.Id, null), new(MapBoundKind.OpenTop, null, null)));
        return set;
    }

    static MapRecordRef AddRoom(MapSurfacePatch floor, int index, MapRecordRef parent, MapWaterDomainDoc outline, float low, float high)
    {
        var room = new MapRecordRef(FormattableString.Invariant($"room-{index}"), floor.Key);
        floor.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Room, parent, null, [], [], [], []));
        floor.Records.Add(new MapPrismDomain(FormattableString.Invariant($"prism-{index}"), 1, room, parent, "", "storey", outline, low, high));
        return room;
    }

    static MapWaterDomainDoc Parabola(MapLatticeFrame frame, int radius, int bottom, int top)
    {
        const int center = 3_145_728, stride = 512;
        var points = Enumerable.Range(-radius, 2 * radius + 1)
            .Select(x => MapLatticeAddress.Corner(center + stride * x, bottom + x * x)).ToList();
        points.Add(MapLatticeAddress.Corner(center + stride * radius, top));
        points.Add(MapLatticeAddress.Corner(center - stride * radius, top));
        return new(frame with { CellUnitMetres = new(1, 1 << 22) }, [], [new(points)]);
    }
}
