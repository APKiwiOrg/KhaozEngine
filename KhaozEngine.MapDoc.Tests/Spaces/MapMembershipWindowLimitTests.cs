using System;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipWindowLimitTests
{
    [Theory]
    [InlineData(256, 4096, null, 0, 0)]
    [InlineData(257, 4096, "MaxMembershipRooms", 257, 256)]
    [InlineData(257, 3, "MaxMembershipRooms", 257, 256)]
    [InlineData(1, 3, "MaxInspectedFaces", 4, 3)]
    public void PreparedWindowDefersTheRoomLimitToAnInScopeQuestion(int rooms, int cornerLimit,
        string? budget, long actual, long limit)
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
        var view = MapOccupiedPartitionRefusalTests.View(surfaces, new MapQueryLimits(MaxInspectedFaces: cornerLimit, MaxRecordReads: 0));
        var scene = new MapScopedScene(original.Source, original.Scope, original.Witness, original.Product, view, null);
        var prepared = MapRoofEvaluationBuffer.Prepare(scene);
        var buffer = Assert.IsType<MapRoofEvaluationBuffer>(prepared.Buffer);
        var point = new MapFramePoint(view.Scope.Frame, new(0.5f, 2, 0.5f));
        var cold = new MapSpaceMembership(view);
        var asked = cold.Query(point);
        var column = cold.Column(point, out var parts);
        buffer.Evaluate(point, MapRoofMode.Auto);
        if (budget is null)
        {
            Assert.Equal(MapMembershipStatus.Resolved, buffer.Status);
            Assert.Equal(buffer.Status, asked.Status);
            Assert.Equal(MapMembershipStatus.Resolved, column.Status);
            Assert.NotEmpty(parts);
            Assert.True(prepared.Counts!.Polygons > 0);
            return;
        }
        Assert.Equal(MapMembershipStatus.CapacityExceeded, buffer.Status);
        var finding = Assert.IsType<MapDocumentFinding>(buffer.Finding);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal(budget, finding.Budget);
        Assert.Equal(actual, finding.ActualCount);
        Assert.Equal(limit, finding.Limit);
        Assert.Equal(buffer.Status, asked.Status);
        Assert.Equal(buffer.Status, column.Status);
        Assert.Equal((finding.Budget, finding.ActualCount, finding.Limit),
            (asked.Finding?.Budget, asked.Finding?.ActualCount, asked.Finding?.Limit));
        Assert.Equal((finding.Budget, finding.ActualCount, finding.Limit),
            (column.Finding?.Budget, column.Finding?.ActualCount, column.Finding?.Limit));
        Assert.Empty(parts);
        Assert.Equal(0, prepared.Counts!.Polygons);
        Assert.Equal(0, prepared.Counts.PhysicalFaces);
        Assert.Equal(0, prepared.Counts.PlannerBytes);
        var strict = MapRoofEvaluationBuffer.Prepare(scene, new MapSceneAdmission(new()), requireCompletePolicy: true);
        Assert.Equal(new MapSceneCapacity(budget, actual, limit), strict.Capacity);
        buffer.Evaluate(new(view.Scope.Frame, new(-100000, 2, -100000)), MapRoofMode.Auto);
        Assert.Equal(MapMembershipStatus.MissingGeometry, buffer.Status);
    }
}
