using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltRebaseDriftTests
{
    private static readonly Vector3 FarOrigin = new(65536, 0, 0);

    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2116")]
    public void TiltedCylinderDriftEnclosesItsRebasedCentreDisplacement()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 9);
        world.AddStatic(new CylinderShape(.25f, 2), new(Vector3.Zero, rotation));
        world.Step(1f / 60);
        world.Rebase(FarOrigin);
        world.Rebase(Vector3.Zero);

        using var lease = world.AcquireQueryReadLease();
        PhysicsEvidenceFace? captured = null;
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.CaptureStaticEvidence(lease,
            new(-3), new(3), 1, Visit));
        var face = Assert.IsType<PhysicsEvidenceFace>(captured);
        double z = rotation.Z, w = rotation.W;
        double norm = z * z + w * w;
        double authoredX = -2 * z * w / norm;
        double authoredY = (w * w - z * z) / norm;
        double displacement = double.Hypot(face.Pose.Position.X - authoredX,
            face.Pose.Position.Y - authoredY);
        Assert.InRange(displacement, double.Epsilon, face.AuthoredDriftMetres);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.Equal(PhysicsEvidenceKind.Cylinder, face.Kind);
            captured = face;
            return true;
        }
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2116")]
    public void MeshDriftEnclosesRebasedVerticesAndWidensTheCapture(bool stepAgain)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        const float authoredX = .3420201f;
        world.AddStatic(new TriangleMeshShape(
            [new(0, 0, 0), new(0, 1, 0), new(0, 0, 1), new(2, 0, 0), new(2, 1, 0), new(2, 0, 1)],
            [0, 1, 2, 3, 4, 5]), Pose.At(new(authoredX, 0, 0)));
        world.Step(1f / 60);
        world.Rebase(FarOrigin);
        var far = Assert.Single(world.CopyLiveLeafEvidence());
        double farDisplacement = Math.Abs(far.bounds.pose.position.x + (double)FarOrigin.X - authoredX);
        Assert.InRange(farDisplacement, double.Epsilon, far.authored_drift);
        world.Rebase(Vector3.Zero);
        if (stepAgain) world.Step(1f / 60);

        using var lease = world.AcquireQueryReadLease();
        double expectedX = (double)authoredX - lease.Origin.X;
        float boundary = (float)expectedX;
        if (boundary < expectedX) boundary = MathF.BitIncrement(boundary);
        int captured = 0;
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.CaptureStaticEvidence(lease,
            new(boundary - 1, -1, -1), new(boundary, 2, 2), 1, Visit));
        Assert.Equal(1, captured);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.Equal(0, face.Feature);
            Assert.Equal(3, points.Length);
            foreach (var point in points)
                Assert.InRange(Math.Abs(point.X - expectedX), double.Epsilon, face.AuthoredDriftMetres);
            captured++;
            return true;
        }
    }
}
