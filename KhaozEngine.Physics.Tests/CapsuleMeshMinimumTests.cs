using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class CapsuleMeshMinimumTests
{
    [Fact]
    public void OverlappingFarWitnessesDoNotMaskACloserFace()
    {
        var left = Witness(0, 2, 2.125);
        var right = Witness(1, 2.0625, 2.1875);
        var nearer = Witness(2, 1, 1);

        var status = CapsuleFeatureMeshQuery.SelectClosest([left, right, nearer], out var selected);

        Assert.Equal(CapsuleFeatureStatus.Complete, status);
        Assert.Equal(nearer.FeatureId, selected.FeatureId);
    }

    [Fact]
    public void OverlappingBestWitnessesStayUnresolved()
    {
        var left = Witness(0, 1, 1.125);
        var right = Witness(1, 1.0625, 1.1875);
        var farther = Witness(2, 2, 2);

        Assert.Equal(CapsuleFeatureStatus.Unresolved,
            CapsuleFeatureMeshQuery.SelectClosest([farther, left, right], out _));
    }

    private static CapsuleFeatureMeshCandidate Witness(int face, double lower, double upper)
    {
        var axis = FeaturePoint.Exact(Vector3.Zero);
        var zero = FeatureNumber.Exact(0);
        var x = lower == upper ? FeatureNumber.Exact(lower) : FeatureNumber.Enclosed(GeometryInterval.Enclose(lower, upper));
        var point = new FeaturePoint(x, zero, zero);
        return new(face, CapsuleFeatureKind.FaceInterior, axis, point, FeaturePoint.Dot(point, point), [face]);
    }
}
