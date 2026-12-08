using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void RepresentedVertexDiscKeepsClosedBoundaryAndAdjacentRadii()
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        using var scene = new SupportFootprintScene();
        Vector3[] local = [new(1, 0, 0), new(1.125f, 0, 0.125f), new(1.125f, 0, 0)];
        var mesh = new TriangleMeshShape(local, [0, 2, 1]);
        var pose = new Pose(Vector3.Zero, rotation);
        SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, pose);
        V vertex = Assert.Single(scene.Faces).ExactVertices!.Aggregate((nearest, point) => point.X < nearest.X ? point : nearest);
        float radius = vertex.X.AsSingle();
        Assert.Equal(R.From(radius), vertex.X);
        Assert.Equal(R.Zero, vertex.Z);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        float[] radii = [radius, MathF.BitDecrement(radius), MathF.BitIncrement(radius)];
        var membership = new GeometrySign[3];
        for (int i = 0; i < radii.Length; i++)
        {
            float r = radii[i];
            var request = Request(radius: r, upper: 1);
            R exactMembership = vertex.X.Square() + vertex.Z.Square() - R.From(r).Square();
            GeometrySign exactSign = exactMembership == R.Zero ? GeometrySign.Zero : exactMembership > R.Zero ? GeometrySign.Positive : GeometrySign.Negative;
            membership[i] = exactSign;
            var members = MemberSentinels(256);
            var joins = Enumerable.Repeat(73UL, 1024).ToArray();
            var before = (SupportFootprintMember[])members.Clone();
            var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            var member = Assert.Single(members.Take(result.Members));
            Assert.Equal(r >= radius, member.HasDiscMaximum);
            SupportFootprintMember[] beforeUnusedMembers = before.Skip(result.Members).ToArray();
            SupportFootprintMember[] afterUnusedMembers = members.Skip(result.Members).ToArray();
            ulong[] beforeUnusedJoins = Enumerable.Repeat(73UL, joins.Length - result.Members * result.JoinWordsPerRow).ToArray();
            ulong[] afterUnusedJoins = joins.Skip(result.Members * result.JoinWordsPerRow).ToArray();
            Assert.Equal(beforeUnusedMembers, afterUnusedMembers);
            Assert.Equal(beforeUnusedJoins, afterUnusedJoins);
        }
        GeometrySign boundarySign = membership[0], outsideRadiusMembership = membership[1], insideRadiusMembership = membership[2];
        Assert.Equal(GeometrySign.Zero, boundarySign);
        Assert.Equal(GeometrySign.Positive, outsideRadiusMembership);
        Assert.Equal(GeometrySign.Negative, insideRadiusMembership);
    }

    [Fact]
    public void RepresentedSourceMapRejectsDualInputAndUsesTwelveBitPatterns()
    {
        var pose = new Pose(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.37f, 0.1f, -0.05f));
        FeaturePoint x = FeaturePoint.Exact(Vector3.UnitX), y = FeaturePoint.Exact(Vector3.UnitY), z = FeaturePoint.Exact(Vector3.UnitZ);
        var interval = FeatureNumber.Enclosed(GeometryInterval.Enclose(0.999999, 1.000001));
        var enclosedX = x with { X = interval };
        var dual = InstalledPoseOperator.CreateForTests(enclosedX, y, z, Vector3.Zero, x, y, z);
        Assert.True(dual.IsResolved);
        Assert.False(dual.X.IsExact);
        var polygon = new SupportPolygon();
        polygon.Begin(new(1), 0, 3);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(dual));
        Assert.False(polygon.HasSource);
        var mismatched = InstalledPoseOperator.CreateForTests(x, y, z, Vector3.Zero, y, x, z);
        Assert.True(mismatched.IsResolved);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(mismatched));
        var reversed = InstalledPoseOperator.CreateForTests(FeaturePoint.Exact(-Vector3.UnitX), y, z, Vector3.Zero, x, y, z);
        Assert.False(reversed.IsResolved);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(reversed));
        var singular = InstalledPoseOperator.CreateForTests(FeaturePoint.Exact(Vector3.Zero), y, z, Vector3.Zero, x, y, z);
        Assert.False(singular.IsResolved);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(singular));
        var map = SupportFootprintSourceFixture.Map(pose);
        polygon.BeginSource(map);
        Vector3[] local = [new(-1, 0, -1), new(-1, 0, 1), new(1, 0, 1)];
        for (int i = 0; i < 3; i++)
        {
            polygon.SetSource(i, local[i]);
            polygon.Set(i, map.Point(local[i]), map.Edge(local[i], local[(i + 1) % 3]));
        }
        polygon.Finish(FeaturePoint.Cross(map.Edge(local[0], local[1]), map.Edge(local[0], local[2])));
        Assert.Equal(GeometrySign.Positive, polygon.SourcePredicates.NormalComponent(polygon, 1));
        var constants = polygon.SourcePredicates.MapDegreesForTests;
        Assert.Equal(9, constants.Count);
        Assert.All(constants, degree => Assert.Equal(0, degree));
        var identity = new SupportPolygonSourceMap(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Zero);
        var comparer = SupportSourceMapComparer.Instance;
        for (int i = 0; i < 12; i++)
        {
            float[] components = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
            components[i] = components[i] == 0 ? -0f : MathF.BitIncrement(components[i]);
            var changed = new SupportPolygonSourceMap(new(components[0], components[1], components[2]),
                new(components[3], components[4], components[5]), new(components[6], components[7], components[8]),
                new(components[9], components[10], components[11]));
            Assert.False(comparer.Equals(identity, changed));
            Assert.NotEqual(comparer.GetHashCode(identity), comparer.GetHashCode(changed));
        }
        using var scene = new SupportFootprintScene();
        PhysicsShape triangle = new TriangleMeshShape([new(-1, 0, -1), new(1, 0, -1), new(0, 0, 1)], [0, 1, 2]);
        StaticHandle first = scene.Install(triangle, Pose.Identity), second = scene.Install(triangle, Pose.Identity);
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, Request(), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(new[] { first, second }, members.Take(result.Members).Select(m => m.Static));
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void RepresentedMeshPoseMissUsesItsActualInverse()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        Vector3[] vertices = [new(-1, 0, -1), new(1, 0, -1), new(-1, 0, 1)];
        var owner = world.AddStatic(new TriangleMeshShape(vertices, [0, 1, 2]), Pose.Identity);
        var request = Request(x: -0.25f, z: -0.25f, radius: 0.125f);
        var before = ReadJoltForm(world, owner, request);
        AssertJoltAxisHeight(before, 0);

        var moved = new Pose(new(0.03125f, 0.125f, -0.03125f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.125f));
        Assert.True(world.ReplaceProofPlacementForTests(owner, 0, moved, new(new(-2), new(2))));
        var current = ReadJoltForm(world, owner, request);
        var basis = JoltRepresented(moved.Orientation);
        R crestX = R.From(request.Axis.X) + R.From(request.Radius);
        var relativeX = crestX - R.From(moved.Position.X);
        var height = R.From(moved.Position.Y) + relativeX * basis.X.Y / basis.X.X;
        var point = new V(crestX, height, R.From(request.Axis.Y));
        var relative = point - V.From(moved.Position);
        var local = basis.Inverse(relative);
        Assert.Equal(R.Zero, local.Y);
        Assert.NotEqual(local, basis.Transpose.Apply(relative));
        Assert.True(local.X > -R.One && local.Z > -R.One && local.X + local.Z < R.Zero);
        Assert.Equal(SupportProposalStatus.Contact, current.Result.AxisVerdict.Status);
        var member = Assert.Single(current.Members, row => row.Static == owner && row.HasDiscMaximum);
        Assert.Equal(0, member.ElementId);
        ContainsCurvedBounds(member.DiscHeightLower, member.DiscHeightUpper, height);
        AssertReplacedJoltForm(before, current);
        Assert.Equal(current.Publication, ReadJoltForm(world, owner, request).Publication);
    }
}
