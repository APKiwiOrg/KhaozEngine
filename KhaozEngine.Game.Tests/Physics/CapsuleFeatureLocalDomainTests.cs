using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class CapsuleFeatureLocalDomainTests
{
    [Theory]
    [InlineData(2048f, CapsuleFeatureStatus.Complete, true)]
    [InlineData(2048.000244140625f, CapsuleFeatureStatus.Unsupported, false)]
    public void LocalVertexAdmissionUsesTheClosedRangeDomain(float magnitude, CapsuleFeatureStatus expected,
        bool correspondenceResolved)
    {
        var basis = new RepresentedBasis(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        Assert.True(InstalledPoseOperator.TryCreateRepresented(Pose.Identity, basis, out var transform));
        Vector3 vertex = new(magnitude, -magnitude, magnitude);
        Assert.Equal(correspondenceResolved, RepresentedGeometryTransforms.PosePoint(Pose.Identity, vertex).IsResolved);
        Assert.Equal(expected, CapsuleFeatureTopology.TransformVertex(vertex, Pose.Identity, transform, out _));
    }

    [Fact]
    public void AdmittedLocalVertexStillRefusesAnOutOfDomainWorldEnclosure()
    {
        var pose = Pose.At(Vector3.UnitX);
        var basis = new RepresentedBasis(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        Assert.True(InstalledPoseOperator.TryCreateRepresented(pose, basis, out var transform));
        Vector3 vertex = new(2048, 0, 0);
        Assert.True(RepresentedGeometryTransforms.PosePoint(pose, vertex).IsResolved);
        Assert.Equal(CapsuleFeatureStatus.Unsupported,
            CapsuleFeatureTopology.TransformVertex(vertex, pose, transform, out _));
    }

    [Fact]
    public void NormalErrorCeilingRefusesWithoutWritingIncidentFaces()
    {
        FeaturePoint axis = FeaturePoint.Exact(new(1f / 1024, 0, 0));
        var uncertain = FeatureNumber.Enclosed(GeometryInterval.Enclose(-1d / 1048576, 1d / 1048576));
        FeatureNumber zero = FeatureNumber.Exact(0);
        var corner = new FeaturePoint(zero, uncertain, zero);
        var normal = GeometryVectorOperations.Publish(GeometryVectorOperations.Normalize(FeaturePoint.Subtract(axis, corner).Bounds));
        var position = GeometryVectorOperations.Publish(corner.Bounds);
        Assert.True(position.IsResolved && (double)position.Error * 4000 <= 1);
        Assert.True(normal.IsResolved && (double)normal.Error * 100000 > 1);

        var sentinel = new CapsuleIncidentFace(123, Vector3.UnitY, 0, CapsuleFeatureKind.FaceInterior);
        CapsuleIncidentFace[] destination = [sentinel, sentinel, sentinel];
        var control = Evaluate(FeaturePoint.Exact(Vector3.Zero));
        Assert.Equal(CapsuleFeatureStatus.Complete, control.Result.Status);
        Assert.Equal(1, control.Result.Written);

        var refused = Evaluate(corner);
        Assert.Equal(CapsuleFeatureStatus.Unresolved, refused.Result.Status);
        Assert.Equal(0, refused.Result.Written);
        refused.CopyTo(destination, out _, default);
        Assert.All(destination, face => Assert.Equal(sentinel, face));

        CapsuleFeatureEvaluation Evaluate(FeaturePoint point)
        {
            FeaturePoint delta = FeaturePoint.Subtract(axis, point);
            return CapsuleFeatureGeometryQuery.Evaluate(0, 6, CapsuleFeatureKind.Vertex, axis, point,
                FeaturePoint.Dot(delta, delta), [0], [FeaturePoint.Exact(Vector3.UnitX)], 256,
                new StaticHandle(1), FeatureNumber.Exact(1f / 2048), destination.Length, default);
        }
    }
}
