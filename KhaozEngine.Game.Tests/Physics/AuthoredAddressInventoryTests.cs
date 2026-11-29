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

    [Fact]
    public void GeneratedCornerOnLocatedPatchRetainsItsAddress()
    {
        Vector3[] points = [Vector3.Zero, Vector3.UnitX, Vector3.One - Vector3.UnitZ, Vector3.UnitY, Vector3.UnitZ];
        var inventory = AuthoredHullInventory.Create(points)!;
        Vector3[] represented = [points[0], points[1], points[2], new(0.25f, 0.75f, 0)];
        var slots = new AuthoredHullAddresses(inventory, [[0, 1, 2, 3]], [0, 1, 2, -1], represented: represented);
        int face = inventory.Face([0, 1, 2]);
        Assert.Equal(face, slots.Feature(0));
        Assert.Equal(face, slots.Feature(3));
        Assert.Equal(face, slots.Feature(8));
        foreach (Vector3 outside in new Vector3[] { new(2, 3, 0), new(0.25f, 0.75f, 0.001f) })
        {
            represented[3] = outside;
            var unproved = new AuthoredHullAddresses(inventory, [[0, 1, 2, 3]], [0, 1, 2, -1], represented: represented);
            Assert.Equal(-1, unproved.Feature(0));
        }
    }

    [Fact]
    public void FragmentAndDiagonalAliasesKeepTheFirstCompatibilitySlot()
    {
        var projection = new SupportFeatureCorrespondence([4, 1, 4, 3, 1, 4, -1]);
        Assert.Equal(0, projection.CompatibilityId(4));
        Assert.Equal(1, projection.CompatibilityId(1));
        Assert.Equal(3, projection.CompatibilityId(3));
        Assert.Equal(-1, projection.CompatibilityId(-1));
    }

    [Theory]
    [MemberData(nameof(PhysicsSpikeWorlds.Backends), MemberType = typeof(PhysicsSpikeWorlds))]
    public void CompoundSecondLeafKeepsUnprovedFootprintFace(bool candidate)
    {
        using var world = PhysicsSpikeWorlds.Create(candidate, Vector3.Zero);
        var points = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) - 0.5f,
            ((i >> 1) & 1) - 1f, ((i >> 2) & 1) - 0.5f)).ToArray();
        points = [.. points, new(0, 1f / (1 << 29), 0)];
        world.AddStatic(new CompoundShape([new(new BoxShape(Vector3.One), Pose.At(new(8, 0, 0))),
            new(new ConvexHullShape(points), Pose.Identity)]), Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var members = new SupportFootprintMember[64];
        var result = ((IPhysicsSupportFootprint)world).QuerySupportFootprint(read,
            SupportFootprintTests.Request(), members, new ulong[64]);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var top = Assert.Single(members.Take(result.Members));
        Assert.InRange(top.ElementId, 256, 511);
        Assert.Equal(-1, top.AuthoredElementId);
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
