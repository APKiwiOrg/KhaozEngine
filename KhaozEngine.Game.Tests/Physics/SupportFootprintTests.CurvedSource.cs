using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact]
    public void CurvedRadicalFallbackKeepsUnsquaredSignsAndExactTies()
    {
        using var diagnostics = new SourceDiagnosticScope();
        var work = NewCurvedWork();
        var arithmetic = new SupportCurvedSourceArithmetic(work);
        arithmetic.Reset(Vector3.UnitY);
        var two = arithmetic.Root(arithmetic.Constant(2)); var eight = arithmetic.Root(arithmetic.Constant(8));
        var tied = arithmetic.Subtract(arithmetic.Multiply(two, eight), arithmetic.Constant(4));
        Assert.Equal(GeometrySign.Zero, arithmetic.Sign(tied));
        Assert.Equal(GeometrySign.Positive, arithmetic.Sign(arithmetic.Add(two, arithmetic.Constant(1))));
        Assert.Equal(GeometrySign.Negative, arithmetic.Sign(arithmetic.Subtract(arithmetic.Constant(1), two)));
        Assert.Equal(GeometrySign.Negative, arithmetic.Sign(arithmetic.Negate(eight)));
        AssertSourceFallbacks();
    }

    // A synthetic leaf at the represented support column of an admitted pose.
    internal static SupportCurvedLeaf RepresentedLeaf(SupportCurvedShape shape, Pose pose, double radius, double half)
    {
        Vector3 column = InstalledPoseOracle.Represented(pose.Orientation).Y.AsSingle();
        return new SupportCurvedLeaf(0, shape, FeaturePoint.Exact(pose.Position).Bounds,
            GeometryVectorOperations.Normalize(FeaturePoint.Exact(column).Bounds), radius, half, default, default,
            default, column);
    }
}
