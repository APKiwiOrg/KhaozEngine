using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

// Exact point classification only. A sweep still has to bind the point to its path and prove its prefix.
public class CapsuleBoxPointWitnessTests
{
    static readonly BoxShape BoxShape = new(new Vector3(0.5f));

    [Fact]
    public void ASeparatedCapsuleHasPositiveSign() =>
        Expect(BoxShape, Pose.Identity, [2, 0, 0], 0.25f, 0.5f, GeometrySign.Positive);

    [Fact]
    public void AnOverlappingCapsuleHasNegativeSign() =>
        Expect(BoxShape, Pose.Identity, [0.625, 0, 0], 0.25f, 0.5f, GeometrySign.Negative);

    [Fact]
    public void AClosedFaceTangencyHasExactlyZeroSign() =>
        Expect(BoxShape, Pose.Identity, [0.75, 0, 0], 0.25f, 0.5f, GeometrySign.Zero);

    [Fact]
    public void AClosedCornerTangencyUsesTheExactPythagoreanRelation() =>
        Expect(BoxShape, Pose.Identity, [0.875, 0, 1], 0.625f, 0.5f, GeometrySign.Zero);

    [Fact]
    public void TheCapsuleAxisExtendsTheFiniteBoxDistanceAlongY() =>
        Expect(BoxShape, Pose.Identity, [0, 1.125, 0], 0.25f, 0.5f, GeometrySign.Negative);

    [Fact]
    public void AZeroLengthAxisUsesTheSphereDistance() =>
        Expect(BoxShape, Pose.Identity, [0, 0.875, 0], 0.25f, 0f, GeometrySign.Positive);

    [Fact]
    public void ExactTranslationRetainsTangency() =>
        Expect(BoxShape, Pose.At(new Vector3(54f, 1.5f, -98f)), [54.75, 1.5, -98],
            0.25f, 0.5f, GeometrySign.Zero);

    [Fact]
    public void ATranslationLosingALowBitCannotBecomeAnExactCoordinate()
    {
        Assert.Equal(-1d, double.Epsilon - 1d);
        Expect(BoxShape, Pose.At(Vector3.UnitX), [double.Epsilon, 0, 0],
            0.25f, 0.5f, GeometrySign.Unresolved);
    }

    [Fact]
    public void AnExpandedExtentLosingALowBitRefuses()
    {
        const float tiny = 1f / (1L << 60);
        Assert.Equal(0.5d, 0.5d + tiny);
        Expect(new BoxShape(new Vector3(0.5f, tiny, 0.5f)), Pose.Identity, [0, 1, 0],
            0.25f, 0.5f, GeometrySign.Unresolved);
    }

    [Fact]
    public void MalformedInputsRefuse()
    {
        Expect(BoxShape, Pose.Identity, [0, 0], 0.25f, 0.5f, GeometrySign.Unresolved);
        Expect(BoxShape, Pose.Identity, [double.NaN, 0, 0], 0.25f, 0.5f, GeometrySign.Unresolved);
        Expect(BoxShape, Pose.Identity, [0, 0, 0], -0.25f, 0.5f, GeometrySign.Unresolved);
        Expect(BoxShape, Pose.Identity, [0, 0, 0], 0.25f, -0.5f, GeometrySign.Unresolved);
    }

    static void Expect(BoxShape shape, Pose pose, double[] centre, float radius, float halfCylinderLength,
        GeometrySign expected)
    {
        Assert.Equal(expected, CapsuleBoxPointWitnessProof.Classify(
            pose.Position, shape.HalfExtents, centre, radius, halfCylinderLength));
    }
}
