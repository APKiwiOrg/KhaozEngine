using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

public class InstalledPoseFeatureTests
{
    internal static Quaternion NearW => new(0, 0, 0, 1f + 1f / (1 << 22));
    internal static Quaternion Yaw => new(0, 0.6f, 0, 0.8f);
    internal static Quaternion Tilt => new(0, 0, 0.6f, 0.8f);
    internal static Quaternion ThreeDimensional => new(0.5f, 0.5f, 0.5f, 0.5f + 1f / (1 << 22));

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void InstalledBoxRobustFaceInteriorPublishesUnchangedErrorBounds()
    {
        Quaternion q = Quaternion.Identity;
        Vector3 translation = Vector3.Zero, proposal = new(0, 1.25f, 0), inward = -Vector3.UnitY;
        Assert.True(InBand(q));
        V t = V.From(translation);
        Face real = BoxTop(Real(q), t, proposal);
        Face represented = BoxTop(Represented(q), t, proposal);
        var shape = new BoxShape(Vector3.One);
        var pose = new Pose(translation, q);
        using var scene = new InstalledPoseScene(PhysicsBackendWorlds.CreateDefault(Vector3.Zero), shape, pose);
        scene.CheckTargetRay(proposal, inward);
        scene.AssertComplete(proposal, real, represented);
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void AuthoredHullAfterHalfTurnKeepsItsFiniteDownwardFace()
    {
        var shape = new ConvexHullShape(HullVertices());
        var rotation = new Quaternion(1, 0, 0, 0);
        var proposal = new Vector3(0, -2.25f, 0);
        Face expected = BoxTop(Real(rotation), V.Zero, proposal, R.Zero, new R(2, 1));
        using var scene = new InstalledPoseScene(PhysicsBackendWorlds.CreateDefault(Vector3.Zero),
            shape, new Pose(Vector3.Zero, rotation));
        scene.CheckTargetRay(proposal, Vector3.UnitY);
        scene.AssertComplete(proposal, expected);
    }

    // Three one-sided mesh rows. No grazing assertion is smuggled into the robust front cases.
    [Theory]
    [InlineData("tilted-front", true)]
    [InlineData("tilted-back", false)]
    [InlineData("three-dimensional-front", true)]
    public void InstalledMeshRequiresForwardAndPinnedLocalSideAgreement(string row, bool front)
    {
        Quaternion q = row == "three-dimensional-front" ? ThreeDimensional : Tilt;
        Assert.True(InBand(q));
        Vector3 proposal = row switch
        {
            "tilted-front" => new(-1.2f, 0.35f, 0),
            "tilted-back" => new(-0.72f, 0.21f, 0),
            "three-dimensional-front" => new(0, 0, 1.25f),
            _ => throw new ArgumentOutOfRangeException(nameof(row)),
        };
        M basis = JoltRepresented(JoltCurvedInstallationOracle.Normalize(q));
        Face represented = Triangle(basis, V.Zero, proposal, front);
        AssertTriangleLocalSide(basis, V.Zero, proposal, front);
        var mesh = new TriangleMeshShape(
            [TriangleA.AsSingle(), TriangleB.AsSingle(), TriangleC.AsSingle()], [0, 1, 2]);
        using var scene = new InstalledPoseScene(PhysicsBackendWorlds.CreateDefault(Vector3.Zero),
            mesh, new Pose(Vector3.Zero, q));
        Vector3 frontControl = row == "three-dimensional-front" ? new(0, 0, 1.25f) : new(-1.2f, 0.35f, 0);
        Vector3 inward = row == "three-dimensional-front" ? -Vector3.UnitZ : new(0.96f, -0.28f, 0);
        scene.CheckTargetRay(frontControl, inward);
        if (front) scene.AssertComplete(proposal, represented);
        else scene.AssertRefused(proposal, CapsuleFeatureStatus.NoFeature);
    }

    static Vector3[] HullVertices() =>
    [
        new(-1, 0, -1), new(1, 0, -1), new(-1, 2, -1), new(1, 2, -1),
        new(-1, 0, 1), new(1, 0, 1), new(-1, 2, 1), new(1, 2, 1),
    ];
}
