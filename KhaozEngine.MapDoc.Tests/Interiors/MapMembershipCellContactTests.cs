using System.Collections.Generic;
using System.Linq;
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
    [Trait("Issue", "2319")]
    [InlineData(MapRowDirection.PositiveZ, 1, 0, 1)]
    [InlineData(MapRowDirection.NegativeZ, 1, 0, 1)]
    [InlineData(MapRowDirection.PositiveZ, 2, 0, 1)]
    [InlineData(MapRowDirection.PositiveZ, 1, 0, 2)]
    [InlineData(MapRowDirection.PositiveZ, 1, .4, 1)]
    public void PlannerKeepsExactRowsAndOnlyTestsTurnedCellsWithThePolygonKernel(
        MapRowDirection rows, int denominator, double yaw, double scale)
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
        if (yaw != 0 || scale != 1)
            poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "target"), new(0, 0, 0, yaw, scale));
        var view = MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(doc.Surfaces, poses, new string('0', 64)));
        MapPatchKey lattice = new("lattice", -1, -1);
        var footprint = new MapSpaceFootprint("bounds", new("world", lattice), lattice, [4094, 4095],
            new(MapBoundKind.SupportFloor, "target", null), new(MapBoundKind.OpenTop, null, null));

        var (actual, work, peak) = Plan(false);
        var (expected, referenceWork, referencePeak) = Plan(true);
        Assert.True(referenceWork.ExactPairTests > 0);
        Assert.Equal(0, referenceWork.RectanglePairTests);
        Assert.Equal(referenceWork.ExactPairTests, work.ExactPairTests + work.RectanglePairTests);
        Assert.Equal(yaw != 0, work.ExactPairTests > 0);
        Assert.Equal(yaw == 0, work.RectanglePairTests > 0);
        Assert.Equal(expected.Bounds.Keys.ToArray(), actual.Bounds.Keys.ToArray());
        Assert.Equal(expected.Bounds[("bounds", false)], actual.Bounds[("bounds", false)]);
        Assert.True(actual.Bounds[("bounds", false)].Select(row => row.Patch).Distinct().Count() > 1);
        Assert.DoesNotContain(("bounds", true), actual.Bounds.Keys);
        Assert.Equal(expected.Patches.Keys.ToArray(), actual.Patches.Keys.ToArray());
        Assert.Equal(expected.Cells, actual.Cells);
        Assert.Equal(expected.Faces, actual.Faces);
        Assert.Equal(expected.Associations, actual.Associations);
        if (yaw == 0 && scale == 1) Assert.True(peak < referencePeak);
        foreach (var mask in expected.Patches)
            Assert.Equal(Enumerable.Range(0, 4096).Where(mask.Value.Contains),
                Enumerable.Range(0, 4096).Where(actual.Patches[mask.Key].Contains));

        (MapMembershipDemandPlan Plan, MapRoofPreparationCounts Work, long Peak) Plan(bool exact)
        {
            var admission = new MapSceneAdmission(new());
            using var preparation = admission.BeginPreparation();
            var counts = new MapRoofPreparationCounts();
            using var build = new MapMembershipBuild(admission, preparation, counts);
            using var owner = admission.Workspace();
            var plan = new MapMembershipDemandPlan(view, [footprint], owner, exactPairsForTests: exact);
            return (plan, counts, admission.PeakBytes);
        }
    }

    static MapExactXz[] Rectangle(int x, int z, int size, int denominator, bool reverseRows = false)
    {
        MapExactValue left = new(x, denominator), right = new(x + size, denominator);
        MapExactValue near = new(z, denominator), far = new(z + size, denominator);
        if (reverseRows) (near, far) = (far, near);
        return [new(left, near), new(right, near), new(right, far), new(left, far)];
    }
}
