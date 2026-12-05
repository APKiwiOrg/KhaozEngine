using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class CapsuleMeshEdgeParityTests
{
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void APerpendicularContactOnANonDyadicMeshSeamIsComplete(bool candidate) =>
        AssertPerpendicularSeam(candidate, 3, new(0.625f, 0), Pose.At(new(1, 0.5625f, 1)),
            static normal => Assert.Equal(Vector3.UnitY, normal));

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void APerpendicularSegmentInteriorContactOnAMeshSeamIsComplete(bool candidate) =>
        AssertPerpendicularSeam(candidate, 4, new(0.625f, 3),
            new Pose(new(1.5f, 0.5625f, 2), new(0.5f, 0.5f, 0.5f, 0.5f)),
            static normal => Assert.True(normal.Y > 0.9999f));

    private static void AssertPerpendicularSeam(bool candidate, float side, CapsuleShape capsule, Pose pose,
        Action<Vector3> assertDirection)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        Vector3[] points = [Vector3.Zero, new(0, 0, side), new(side, 0, side), new(side, 0, 0)];
        world.AddStatic(new TriangleMeshShape(points, [0, 2, 1, 0, 3, 2]), Pose.Identity);
        var contacts = (IPhysicsCapsuleContacts)world;
        var destination = new CapsuleContact[8];
        var result = contacts.QueryCapsuleContacts(capsule, pose, 0, destination);

        Assert.True(result.Complete);
        Assert.NotEqual(0, result.Written);
        Assert.All(destination[..result.Written], contact =>
        {
            assertDirection(contact.Normal);
            Assert.InRange(-0.0625f, contact.Separation - result.CertifiedErrorMetres,
                contact.Separation + result.CertifiedErrorMetres);
        });
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void FlatSeamHasOnlyFloorNormalsAndExposedEdgeRetainsItsNormal(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        Vector3[] vertices = [new(-4, 0, -4), new(-4, 0, 4), new(4, 0, 4), new(4, 0, -4)];
        world.AddStatic(new TriangleMeshShape(vertices, [0, 2, 1, 0, 3, 2]), Pose.Identity);
        var contacts = (IPhysicsCapsuleContacts)world;
        var capsule = new CapsuleShape(0.3f, 0.9f);
        var destination = new CapsuleContact[16];
        var seam = contacts.QueryCapsuleContacts(capsule, Pose.At(new(0.02f, 0.751f, 0)), 0.002f, destination);
        Assert.True(seam.Complete);
        Assert.NotEqual(0, seam.Written);
        Assert.All(destination[..seam.Written], contact => Assert.True(contact.Normal.Y > 0.9999f));

        const float horizontalGap = 0.06f;
        const float verticalGap = 0.29f;
        var edge = contacts.QueryCapsuleContacts(capsule,
            Pose.At(new(4 + horizontalGap, capsule.Length * 0.5f + verticalGap, 0)), 0.002f, destination);
        Assert.True(edge.Complete);
        var expected = Vector3.Normalize(new(horizontalGap, verticalGap, 0));
        Assert.Contains(destination[..edge.Written], contact => Vector3.Dot(contact.Normal, expected) > 0.9999f);
    }
}
