using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class AuthoredAddressInventoryTests
{
    [Fact]
    public void ARemovedCookedFaceDoesNotRenumberAnAuthoredFace()
    {
        var source = AuthoredHullInventory.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ])!;
        var complete = new AuthoredHullAddresses(source,
            [[0, 2, 1], [0, 1, 3], [0, 3, 2], [1, 2, 3]], [0, 1, 2, 3]);
        var subset = new AuthoredHullAddresses(source, [[1, 2, 3]], [0, 1, 2, 3]);

        Assert.Equal(3, complete.Feature(3));
        Assert.Equal(complete.Feature(3), subset.Feature(0));
        Assert.Equal(source.VertexAddress(3), subset.Feature(7));

        var added = new AuthoredHullAddresses(source, [[1, 2, 3], [0, 1, 4]], [0, 1, 2, 3, -1]);
        Assert.Equal(complete.Feature(3), added.Feature(0));
        Assert.Equal(-1, added.Feature(1));
    }

    [Fact]
    public void CoplanarSplitFacesShareTheSourceFaceAndDoNotInventAnEdge()
    {
        Vector3[] corners =
        [
            new(-1, -1, -1), new(1, -1, -1), new(-1, 1, -1), new(1, 1, -1),
            new(-1, -1, 1), new(1, -1, 1), new(-1, 1, 1), new(1, 1, 1),
        ];
        var source = AuthoredHullInventory.Create(corners)!;
        int face = source.Face([0, 2, 3, 1]);

        Assert.True(face >= 0);
        Assert.Equal(face, source.Face([0, 2, 3]));
        Assert.Equal(face, source.Face([0, 3, 1]));
        Assert.Equal(face, source.EdgeAddress(0, 3));
        Assert.NotEqual(face, source.EdgeAddress(0, 1));
    }

    [SpikeCandidateFact]
    public void PartitionedHullMapsTheOuterBoundaryToTheAuthoredInventory()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle owner = world.AddStatic(CertifiedGeneralSweepFixture.OverFaceCapHull(), Pose.Identity);
        using var lease = world.AcquireQueryReadLease();
        int[] boundary = world.ReadAuthoredBoundary(lease, owner);

        Assert.Equal(Enumerable.Range(0, 257), boundary);
    }

    [Fact]
    public void DuplicateAuthoredMeshCornersUseTheFirstSourceAddress()
    {
        var mesh = new TriangleMeshShape([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitX,
            Vector3.Zero, -Vector3.UnitZ], [0, 1, 2, 3, 4, 5]);
        var source = new AuthoredMeshInventory(mesh);

        Assert.Equal(source.Vertex(0), source.Vertex(4));
        Assert.Equal(source.Vertex(1), source.Vertex(3));
        Assert.Equal(source.Edge(0), source.Edge(3));
        Assert.NotEqual(source.Edge(0), source.Edge(4));
    }
}
