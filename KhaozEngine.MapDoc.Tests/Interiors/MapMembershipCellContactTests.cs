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
using KhaozEngine.Tests.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Interiors;

public sealed class MapMembershipCellContactTests
{
    const double ExactStep = 1.0 / 1048576;

    [Theory]
    [InlineData(1, 0, 1, 1, true)]
    [InlineData(1, 1, 1, 1, true)]
    [InlineData(1048577, 0, 1, 1048576, false)]
    [InlineData(1, 1, 2, 4, true)]
    [InlineData(3, 1, 2, 4, true)]
    public void ClosedRectangleContactMatchesExactKernel(int x, int z, int size, int denominator, bool touching)
    {
        var a = Rectangle(0, 0, 1, 1);
        var b = Rectangle(x, z, size, denominator, reverseRows: true);
        Assert.True(MapMembershipCellContact.TryRectangle(a, out var first));
        Assert.True(MapMembershipCellContact.TryRectangle(b, out var second));
        Assert.Equal(touching, MapMembershipCellContact.TouchesExact(a, b));
        Assert.Equal(touching, first.Touches(second));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-4611686018427387904L)]
    [InlineData(4611686018427387904L)]
    public void FilteredContactMatchesExactAtEdgesAndLargeOffsets(long origin)
    {
        var random = new Random(739);
        int contacts = 0, misses = 0;
        for (int i = 0; i < 64; i++)
        {
            int radius = random.Next(1, 20);
            int near = random.Next(-2, 3);
            long denominator = origin == 0 ? 1 << 20 : 1;
            var a = Diamond(origin, origin, radius, denominator);
            var b = Diamond(origin + 2 * radius + near, origin, radius, denominator);
            bool expected = MapMembershipCellContact.TouchesExact(a, b);
            Assert.Equal(near <= 0, expected);
            Assert.Equal(expected, MapMembershipCellContact.Touches(a, b));
            if (expected) contacts++; else misses++;
        }
        Assert.True(contacts > 0 && misses > 0);

        static MapExactXz[] Diamond(long x, long z, int radius, long d) =>
        [
            new(new(x - radius, d), new(z, d)),
            new(new(x, d), new(z - radius, d)),
            new(new(x + radius, d), new(z, d)),
            new(new(x, d), new(z + radius, d))
        ];
    }

    [Theory]
    [Trait("Issue", "2319")]
    [InlineData(MapRowDirection.PositiveZ, 1, 0, 1, true, 0, 0)]
    [InlineData(MapRowDirection.NegativeZ, 1, 0, 1, true, 0, 0)]
    [InlineData(MapRowDirection.PositiveZ, 2, 0, 1, true, 0, 0)]
    [InlineData(MapRowDirection.PositiveZ, 1, 0, 2, true, 0, 0)]
    [InlineData(MapRowDirection.PositiveZ, 1, .4, 1, false, 0, 0)]
    [InlineData(MapRowDirection.PositiveZ, 1, Math.PI / 2, 1, true, 0, 0)]
    [InlineData(MapRowDirection.PositiveZ, 1, 0, 1, true, ExactStep, 0)]
    [InlineData(MapRowDirection.PositiveZ, 1, 0, 1, true, -ExactStep, 0)]
    [InlineData(MapRowDirection.PositiveZ, 2, 0, 1, true, .25, .25)]
    public void PlannerKeepsExactRowsAndSelectsTheKernelByCellShape(
        MapRowDirection rows, int denominator, double yaw, double scale, bool axisAligned, double offsetX, double offsetZ)
    {
        MapEffectiveTransform? pose = yaw == 0 && scale == 1 && offsetX == 0 && offsetZ == 0
            ? null : new(offsetX, 0, offsetZ, yaw, scale);
        var (view, footprint) = UnitFootprint(rows, denominator, pose);
        var (actual, work, peak) = Plan(view, footprint, new(new()), false);
        var (expected, referenceWork, referencePeak) = Plan(view, footprint, new(new()), true);
        Assert.True(referenceWork.ExactPairTests > 0);
        Assert.Equal(0, referenceWork.RectanglePairTests);
        Assert.Equal(referenceWork.ExactPairTests, work.ExactPairTests + work.RectanglePairTests);
        Assert.Equal(axisAligned, work.RectanglePairTests > 0);
        Assert.Equal(!axisAligned, work.ExactPairTests > 0);
        Assert.Equal(expected.Bounds.Keys.ToArray(), actual.Bounds.Keys.ToArray());
        var lowerRows = actual.Bounds[("bounds", false)];
        Assert.Equal(expected.Bounds[("bounds", false)], lowerRows);
        Assert.NotEmpty(lowerRows);
        if (offsetX == 0 && offsetZ == 0) Assert.True(lowerRows.Select(row => row.Patch).Distinct().Count() > 1);
        Assert.DoesNotContain(("bounds", true), actual.Bounds.Keys);
        Assert.Equal(expected.Patches.Keys.ToArray(), actual.Patches.Keys.ToArray());
        Assert.Equal(expected.Cells, actual.Cells);
        Assert.Equal(expected.Faces, actual.Faces);
        Assert.Equal(expected.Associations, actual.Associations);
        if (pose is null) Assert.True(peak < referencePeak);
        foreach (var mask in expected.Patches)
            Assert.Equal(Enumerable.Range(0, 4096).Where(mask.Value.Contains),
                Enumerable.Range(0, 4096).Where(actual.Patches[mask.Key].Contains));
    }

    [Theory]
    [Trait("Issue", "2319")]
    [InlineData(true, 32768, 0)]
    [InlineData(false, 1024, 128 + 2304)]
    public void PlannerDiscoverySavingsCanExposeThePendingMaskRefusal(bool exact, int discovery, int associationAndMask)
    {
        var (view, footprint) = UnitFootprint(MapRowDirection.PositiveZ, 1, null);
        const long controlsAndIndex = 1024 + 128 + 4 * 256;
        const long allowance = controlsAndIndex + 1024 + 128;
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: allowance));

        var refusal = Assert.Throws<MapSceneCapacityException>(() => Plan(view, footprint, admission, exact));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, refusal.Capacity.Finding.Reason);
        Assert.Equal(new MapSceneCapacity(nameof(MapSceneLimits.MaxPreparedBytes), controlsAndIndex + discovery + associationAndMask, allowance),
            refusal.Capacity);
        Assert.Equal(0, admission.WorkspaceBytes);
        Assert.Equal(0, admission.RetainedBytes);
    }

    static (MapScopedSurfaces View, MapSpaceFootprint Footprint) UnitFootprint(
        MapRowDirection rows, int denominator, MapEffectiveTransform? targetPose)
    {
        var doc = AcquisitionBoundFixtures.Document();
        AcquisitionBoundFixtures.Surface(doc, "lattice", MapSurfaceRole.SupportFloor);
        AcquisitionBoundFixtures.Surface(doc, "target", MapSurfaceRole.SupportFloor, new(1, denominator));
        doc.Surfaces.Refs[1] = doc.Surfaces.Refs[1] with { Frame = doc.Surfaces.Refs[1].Frame with { RowDirection = rows } };
        for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
                AcquisitionBoundFixtures.Add(doc, AcquisitionBoundFixtures.Patch(new("target", x, z), 0,
                    x < 0 ? 60 : 0, z < 0 ? 60 : 0, 4, 4));
        var poses = new Dictionary<string, MapEffectiveTransform>();
        if (targetPose is { } pose)
            poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "target"), pose);
        var view = MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(doc.Surfaces, poses, new string('0', 64)));
        MapPatchKey lattice = new("lattice", -1, -1);
        var footprint = new MapSpaceFootprint("bounds", new("world", lattice), lattice, [4094, 4095],
            new(MapBoundKind.SupportFloor, "target", null), new(MapBoundKind.OpenTop, null, null));
        return (view, footprint);
    }

    static (MapMembershipDemandPlan Plan, MapRoofPreparationCounts Work, long Peak) Plan(
        MapScopedSurfaces view, MapSpaceFootprint footprint, MapSceneAdmission admission, bool exact)
    {
        using var preparation = admission.BeginPreparation();
        var counts = new MapRoofPreparationCounts();
        using var build = new MapMembershipBuild(admission, preparation, counts);
        using var owner = admission.Workspace();
        var plan = new MapMembershipDemandPlan(view, [footprint], owner, exactPairsForTests: exact);
        return (plan, counts, admission.PeakBytes);
    }

    static MapExactXz[] Rectangle(int x, int z, int size, int denominator, bool reverseRows = false)
    {
        MapExactValue left = new(x, denominator), right = new(x + size, denominator);
        MapExactValue near = new(z, denominator), far = new(z + size, denominator);
        if (reverseRows) (near, far) = (far, near);
        return [new(left, near), new(right, near), new(right, far), new(left, far)];
    }
}
