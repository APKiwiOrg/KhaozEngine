using System;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Interiors;

public sealed class MapMembershipProductSharingTests
{
    [Fact]
    public void FrozenBoundRows_HaveAThirtyTwoByteLayout()
    {
        Assert.Equal(32, System.Runtime.CompilerServices.Unsafe.SizeOf<MapMembershipFrozenBoundStore.Row>());
    }

    [Theory]
    [InlineData("generation")]
    [InlineData("closure")]
    [InlineData("record")]
    [InlineData("record version")]
    [InlineData("lattice")]
    [InlineData("frame")]
    [InlineData("pose")]
    [InlineData("slots")]
    public void FootprintIdentity_RequiresEveryGeometryInputRatherThanEqualCounts(string changed)
    {
        var original = new MapMembershipFootprintIdentity.Inputs("generation", "closure", "record", "record-version",
            new("floor", 0, 0), MapLatticeFrame.ImportedMetreCentimetre, null);
        var a = new MapMembershipFootprintIdentity(original, [0]);
        Assert.Equal(a, new MapMembershipFootprintIdentity(original, [0]));
        var inputs = changed switch
        {
            "generation" => original with { Generation = "another-generation" },
            "closure" => original with { Closure = "another-closure" },
            "record" => original with { Record = "another-record" },
            "record version" => original with { RecordVersion = "another-record-version" },
            "lattice" => original with { Lattice = new("floor", 1, 0) },
            "frame" => original with { Frame = new(new(2, 1), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0) },
            "pose" => original with { Pose = new(.25, 0, 0, 0, 1) },
            "slots" => original,
            _ => throw new ArgumentOutOfRangeException(nameof(changed))
        };
        Assert.NotEqual(a, new MapMembershipFootprintIdentity(inputs, [changed == "slots" ? 1 : 0]));
    }

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public void MatchingBuffers_SharePhysicalFootprintPagesAndRetireInAnyOrder(int a, int b, int c)
    {
        using var native = MapMembershipIntervalFixtures.Create("plain");
        var scene = NativeSceneFixtures.Open(native, false).Acquire(MapMembershipIntervalTests.Scope()).Scene!;
        var admission = new MapSceneAdmission(new());
        var first = MapRoofEvaluationBuffer.Prepare(scene, admission).Buffer!;
        var second = MapRoofEvaluationBuffer.Prepare(scene, admission).Buffer!;
        var third = MapRoofEvaluationBuffer.Prepare(scene, admission).Buffer!;
        var buffers = new[] { first, second, third };
        try
        {
            Assert.True(admission.RetainedBytes < first.RetainedBytes + second.RetainedBytes + third.RetainedBytes,
                "Matching footprint geometry must have one physical root receipt across three buffers.");
            var inside = new MapFramePoint(WorldFrame.Origin, new(.25f, 1, .25f));
            var outside = new MapFramePoint(WorldFrame.Origin, new(-1, 1, -1));
            first.Evaluate(inside, MapRoofMode.Auto);
            second.Evaluate(outside, MapRoofMode.Auto);
            third.Evaluate(inside, MapRoofMode.Auto);
            Assert.Equal(MapMembershipStatus.Resolved, first.Status);
            Assert.Equal(MapMembershipStatus.Outside, second.Status);
            Assert.Equal("world", third.SpaceId);
            Assert.Equal(3 * (MapMembershipCompactInventory.Retained - MapMembershipCompactInventory.Shared) +
                MapMembershipCompactInventory.Shared + MapMembershipCompactInventory.Cache, admission.RetainedBytes);
            Assert.Equal(0, first.Counts.FootprintCacheHits);
            Assert.Equal(1, second.Counts.FootprintCacheHits);
            Assert.Equal(1, third.Counts.FootprintCacheHits);
            buffers[a].PreparationOwnership!.Dispose();
            buffers[b].PreparationOwnership!.Dispose();
            buffers[c].Evaluate(inside, MapRoofMode.Auto);
            Assert.Equal("world", buffers[c].SpaceId);
            Assert.Equal(MapMembershipCompactInventory.Root, admission.RetainedBytes);
        }
        finally
        {
            first.PreparationOwnership!.Dispose(); second.PreparationOwnership!.Dispose(); third.PreparationOwnership!.Dispose();
        }
        Assert.Equal(0, admission.RetainedBytes);
        Assert.Equal(0, admission.WorkspaceBytes);
    }

    [Fact]
    public void TwoWindows_ChargeTheWholeSharedObligationOnceRegardlessOfBufferCount()
    {
        using var native = MapMembershipIntervalFixtures.Create("plain");
        var scene = NativeSceneFixtures.Open(native, false).Acquire(MapMembershipIntervalTests.Scope()).Scene!;
        var admission = new MapSceneAdmission(new());
        MapRoofEvaluationBuffer first;
        using (admission.LimitPreparation(1000000, "First")) first = MapRoofEvaluationBuffer.Prepare(scene, admission).Buffer!;
        using var secondWindow = admission.LimitPreparation(1000000, "Second");
        var windowIdentity = Assert.IsType<MapPreparationLedger.Window>(admission.WindowIdentity);
        var second = MapRoofEvaluationBuffer.Prepare(scene, admission).Buffer!;
        var third = MapRoofEvaluationBuffer.Prepare(scene, admission).Buffer!;
        try
        {
            long privateBytes = MapMembershipCompactInventory.Retained - MapMembershipCompactInventory.Shared;
            Assert.Equal(2 * privateBytes + MapMembershipCompactInventory.Shared, windowIdentity.Total);
            Assert.Equal(3 * privateBytes + MapMembershipCompactInventory.Footprint + 2 * 512 +
                MapMembershipCompactInventory.Cache, admission.RetainedBytes);
            first.PreparationOwnership!.Dispose();
            Assert.Equal(2 * privateBytes + MapMembershipCompactInventory.Shared, windowIdentity.Total);
            second.PreparationOwnership!.Dispose();
            Assert.Equal(MapMembershipCompactInventory.Retained, windowIdentity.Total);
        }
        finally
        {
            first.PreparationOwnership!.Dispose(); second.PreparationOwnership!.Dispose(); third.PreparationOwnership!.Dispose();
        }
        Assert.Equal(0, windowIdentity.Total);
        Assert.Equal(0, admission.RetainedBytes);
    }

    [Fact]
    public void SharedGeometry_PreservesPrivateScopeFailuresAndBoundRows()
    {
        using var native = MapMembershipIntervalFixtures.Create("prism");
        var source = NativeSceneFixtures.Open(native, false);
        var scope = MapMembershipIntervalTests.Scope();
        var complete = source.Acquire(scope).Scene!;
        var floorOnly = source.Acquire(scope with { Surfaces = scope.Surfaces with { MaxY = .5f } }).Scene!;
        var admission = new MapSceneAdmission(new());
        var first = MapRoofEvaluationBuffer.Prepare(complete, admission).Buffer!;
        var second = MapRoofEvaluationBuffer.Prepare(floorOnly, admission).Buffer!;
        try
        {
            var point = new MapFramePoint(WorldFrame.Origin, new(.25f, 1, .25f));
            first.Evaluate(point, MapRoofMode.Auto); second.Evaluate(point, MapRoofMode.Auto);
            Assert.Equal(MapMembershipStatus.Resolved, first.Status);
            Assert.Equal(MapMembershipStatus.MissingGeometry, second.Status);
            Assert.Equal(1, second.Counts.FootprintCacheHits);
            Assert.NotSame(first.BoundRowsIdentityForTests, second.BoundRowsIdentityForTests);
        }
        finally { first.PreparationOwnership!.Dispose(); second.PreparationOwnership!.Dispose(); }
        Assert.Equal(0, admission.RetainedBytes);

    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SeparatelyCapturedSources_ShareFootprintsOnlyWithTheSameContent(bool changeSource)
    {
        using var a = MapMembershipIntervalFixtures.Create("plain");
        using var b = MapMembershipIntervalFixtures.Create("plain");
        if (changeSource) b.Document.Bounds.MaxX += 1;
        var firstScene = NativeSceneFixtures.Open(a, false).Acquire(MapMembershipIntervalTests.Scope()).Scene!;
        var secondScene = NativeSceneFixtures.Open(b, false).Acquire(MapMembershipIntervalTests.Scope()).Scene!;
        Assert.NotSame(firstScene.Source, secondScene.Source);
        Assert.Equal(!changeSource, firstScene.Source.SourceGeneration == secondScene.Source.SourceGeneration);
        var admission = new MapSceneAdmission(new());
        var first = MapRoofEvaluationBuffer.Prepare(firstScene, admission).Buffer!;
        var second = MapRoofEvaluationBuffer.Prepare(secondScene, admission).Buffer!;
        try
        {
            Assert.Equal(changeSource ? 0 : 1, second.Counts.FootprintCacheHits);
            long unique = 2 * MapMembershipCompactInventory.Retained + MapMembershipCompactInventory.Cache -
                (changeSource ? 0 : MapMembershipCompactInventory.Shared);
            Assert.Equal(unique, admission.RetainedBytes);
        }
        finally { first.PreparationOwnership!.Dispose(); second.PreparationOwnership!.Dispose(); }
        Assert.Equal(0, admission.RetainedBytes);
    }
}
