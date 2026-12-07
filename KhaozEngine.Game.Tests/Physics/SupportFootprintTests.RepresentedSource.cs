using System;
using System.Linq;
using System.Numerics;
using BepuPhysics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RepresentedVertexDiscKeepsClosedBoundaryAndAdjacentRadii(bool candidate)
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        M represented = InstalledPoseOracle.Represented(rotation);
        using var scene = new SupportFootprintScene(candidate);
        Vector3[] local = candidate
            ? [new(1, 0, 0), new(1.125f, 0, 0.125f), new(1.125f, 0, 0)]
            : [new(1, 0, 0), new(1.125f, 0, 0.125f), new(1.125f, 0, -0.125f)];
        var mesh = new TriangleMeshShape(local, [0, 2, 1]);
        var pose = new Pose(Vector3.Zero, rotation);
        V vertex = represented.Apply(V.From(local[0]));
        if (candidate)
        {
            SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, pose);
            vertex = Assert.Single(scene.Faces).ExactVertices!.Aggregate((nearest, point) => point.X < nearest.X ? point : nearest);
        }
        else
        {
            scene.Install(mesh, pose);
            Assert.Equal(0.7960838079452515, (double)represented.X.X.AsSingle());
            Assert.True(BepuInstalledPose.TryCreate(new RigidPose(Vector3.Zero, rotation), out var old));
            // The dual transform enclosure straddles the exact closed vertex.
            R square = vertex.X.Square();
            Assert.True(R.From(old.X.X.Bounds.Lower).Square() - square < R.Zero);
            Assert.Equal(R.Zero, R.From(old.X.X.Bounds.Upper).Square() - square);
            FeaturePoint oldVertex = old.Point(Vector3.UnitX, exactZeroProducts: true);
            Assert.True(R.From(oldVertex.X.Bounds.Lower).Square() - square < R.Zero);
            Assert.True(R.From(oldVertex.X.Bounds.Upper).Square() - square > R.Zero);
        }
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
            if (!candidate)
            {
                SupportPolygon polygon = Assert.Single(CapturedMesh(scene, request));
                Assert.Equal(exactSign, polygon.SourcePredicates.VertexDisc(polygon, 0,
                    FeaturePoint.Exact(Vector3.Zero), FeatureNumber.Exact(r)));
            }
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
        var pose = new RigidPose(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.37f, 0.1f, -0.05f));
        Assert.True(BepuInstalledPose.TryCreate(pose, out var dual));
        Assert.False(dual.X.IsExact && dual.Y.IsExact && dual.Z.IsExact);
        var polygon = new SupportPolygon();
        polygon.Begin(new(1), 0, 3);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(dual));
        Assert.False(polygon.HasSource);
        FeaturePoint x = FeaturePoint.Exact(Vector3.UnitX), y = FeaturePoint.Exact(Vector3.UnitY), z = FeaturePoint.Exact(Vector3.UnitZ);
        var mismatched = InstalledPoseOperator.CreateForTests(x, y, z, Vector3.Zero, y, x, z);
        Assert.True(mismatched.IsResolved);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(mismatched));
        var reversed = InstalledPoseOperator.CreateForTests(FeaturePoint.Exact(-Vector3.UnitX), y, z, Vector3.Zero, x, y, z);
        Assert.False(reversed.IsResolved);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(reversed));
        var singular = InstalledPoseOperator.CreateForTests(FeaturePoint.Exact(Vector3.Zero), y, z, Vector3.Zero, x, y, z);
        Assert.False(singular.IsResolved);
        Assert.Throws<InvalidOperationException>(() => polygon.BeginSource(singular));
        var map = SupportFootprintSourceFixture.Map(new(pose.Position, pose.Orientation));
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

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RepresentedMeshPoseMissUsesItsActualInverse(bool candidate)
    {
        if (candidate)
        {
            JoltRepresentedMeshPoseMissUsesItsPosedTriangles();
            return;
        }

        using var counters = new WorldFormCounters();
        using var scene = new SupportFootprintScene(candidate);
        var pose = new Pose(new(0, 0.125f, 0), Quaternion.CreateFromYawPitchRoll(0.37f, 0.1f, -0.05f));
        StaticHandle owner = scene.Install(new TriangleMeshShape([new(-2, 0, -2), new(2, 0, -2), new(-2, 0, 2), new(2, 0, 2)],
            [0, 1, 2, 1, 3, 2]), pose);
        var request = Request();
        SupportQueryCounts firstCounts = Check();
        object first = MeshForm(MeshForms(scene.World), owner, 0);
        Assert.True(firstCounts.WorldFormBuilds > 0);
        SupportQueryDiagnostics.Reset();
        SupportQueryCounts hitCounts = Check();
        Assert.Equal(0, hitCounts.WorldFormBuilds);
        Assert.Equal(0, hitCounts.MeshTriangleCaptures);
        var sim = SimulationOf(scene.World);
        var handle = HandlesOf(scene.World)[owner.Value].Handle;
        sim.Statics.GetDescription(handle, out var description);
        pose = pose with { Position = new(0.03125f, 0.125f, -0.03125f), Orientation = Quaternion.CreateFromYawPitchRoll(0.31f, 0.13f, -0.07f) };
        description.Pose = new(pose.Position, pose.Orientation);
        sim.Statics.ApplyDescription(handle, description);
        scene.Capture(owner);
        SupportQueryDiagnostics.Reset();
        SupportQueryCounts missCounts = Check();
        Assert.Equal(0, missCounts.WorldFormBuilds);
        Assert.True(missCounts.MeshTriangleCaptures > 0);
        Assert.Same(first, MeshForm(MeshForms(scene.World), owner, 0));

        SupportQueryCounts Check()
        {
            using var lease = scene.AcquireQueryReadLease();
            var members = new SupportFootprintMember[256];
            var joins = new ulong[1024];
            var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
            SupportQueryCounts captured = SupportQueryDiagnostics.Snapshot();
            CheckQueryOracle(scene, request, result, members, joins);
            Assert.Equal(new[] { 0, 1 }, members.Take(result.Members).Select(m => m.ElementId));
            string optimized = Describe(result, members, joins);
            using (SupportReferenceEvaluation.Begin())
            {
                var reference = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
                Assert.Equal(optimized, Describe(reference, members, joins));
            }
            Assert.True(BepuInstalledPose.TryCreateSupport(new RigidPose(pose.Position, pose.Orientation), out var map));
            M exact = InstalledPoseOracle.Represented(pose.Orientation);
            Assert.True(SupportFootprintBounds.TryCreate(request, out var bounds));
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new((i & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X,
                    (i & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y, (i & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z);
                FeaturePoint offset = FeaturePoint.Subtract(FeaturePoint.Exact(corner), map.Translation);
                var actual = new GeometryVector(FeaturePoint.Dot(map.InverseTransposeX, offset).Bounds,
                    FeaturePoint.Dot(map.InverseTransposeY, offset).Bounds, FeaturePoint.Dot(map.InverseTransposeZ, offset).Bounds);
                V expected = exact.Inverse(V.From(corner) - V.From(pose.Position));
                InstalledSupportPoseTests.Encloses(actual, expected);
                Assert.NotEqual(expected, exact.Transpose.Apply(V.From(corner) - V.From(pose.Position)));
            }
            foreach (SupportPolygon polygon in CapturedMesh(scene, request))
            {
                V[] vertices = SupportFootprintExactOracle.Vertices(scene.Faces.Single(f => f.ElementId == polygon.ElementId));
                InstalledSupportPoseTests.Encloses(polygon.Normal.Bounds, V.Cross(vertices[1] - vertices[0], vertices[2] - vertices[0]));
            }
            return captured;
        }
        string Describe(SupportFootprintResult r, SupportFootprintMember[] m, ulong[] j) =>
            InstalledSupportPoseTests.Raw(r, scene.World, r.Lease!) + " " +
            string.Join(" ", m.Take(r.Members).Select(v => InstalledSupportPoseTests.Raw(v, scene.World, r.Lease!))) + " " +
            string.Join(" ", j.Take(r.Members * r.JoinWordsPerRow));
    }

    static void JoltRepresentedMeshPoseMissUsesItsPosedTriangles()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.Create(true, Vector3.Zero);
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
