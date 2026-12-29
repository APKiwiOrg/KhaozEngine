using System;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipWindowLimitTests
{
    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(68)]
    public void PreparedWindowDefersTheRoomLimitToAnInScopeQuestion(int rooms)
    {
        using var fixture = NativeSceneFixtures.Create("empty");
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(-10, -10), new(10, 10), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(-10, -10, -10, 10, 10, 10), MapSceneChannels.All);
        var original = NativeSceneFixtures.Open(fixture, false).Acquire(scope).Scene!;
        var surfaces = MapOccupiedPartitionRefusalTests.Scene(rooms);
        var patch = surfaces.Patches[new("floor", 0, 0)];
        var parent = new MapRecordRef("exterior", patch.Key);
        for (int p = 0; p < patch.Records.Count; p++)
            patch.Records[p] = patch.Records[p] switch
            {
                MapPrismDomain prism => prism with { Parent = parent },
                MapSpaceDoc { Kind: MapSpaceKind.Room } room => room with { Parent = parent },
                var record => record
            };
        var view = MapOccupiedPartitionRefusalTests.View(surfaces);
        var scene = new MapScopedScene(original.Source, original.Scope, original.Witness, original.Product, view, null);
        var prepared = MapRoofEvaluationBuffer.Prepare(scene);
        var buffer = Assert.IsType<MapRoofEvaluationBuffer>(prepared.Buffer);
        buffer.Evaluate(new(view.Scope.Frame, new(0.5f, 2, 0.5f)), MapRoofMode.Auto);
        if (rooms <= 64)
        {
            Assert.Equal(MapMembershipStatus.Resolved, buffer.Status);
            Assert.True(prepared.Counts!.Polygons > 0);
            return;
        }
        Assert.Equal(MapMembershipStatus.CapacityExceeded, buffer.Status);
        var finding = Assert.IsType<MapDocumentFinding>(buffer.Finding);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal("MaxRecordReads", finding.Budget);
        Assert.Equal(rooms, finding.ActualCount);
        Assert.Equal(64, finding.Limit);
        Assert.Equal(0, prepared.Counts!.Polygons);
        Assert.Equal(0, prepared.Counts.PhysicalFaces);
        Assert.Equal(0, prepared.Counts.PlannerBytes);
        var strict = MapRoofEvaluationBuffer.Prepare(scene, new MapSceneAdmission(new()), requireCompletePolicy: true);
        Assert.Equal(new MapSceneCapacity("MaxRecordReads", rooms, 64), strict.Capacity);
        buffer.Evaluate(new(view.Scope.Frame, new(-100000, 2, -100000)), MapRoofMode.Auto);
        Assert.Equal(MapMembershipStatus.MissingGeometry, buffer.Status);
    }
}
