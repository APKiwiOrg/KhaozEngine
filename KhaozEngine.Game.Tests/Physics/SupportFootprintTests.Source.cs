using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BepuPhysics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact]
    public void SourceExpansionKeepsSubnormalDegreeEightTerms()
    {
        var value = new SupportSourceCoefficient();
        value.Reset();
        value.AddScalar(float.Epsilon);
        var square = new SupportSourceCoefficient();
        square.Reset();
        square.AddProduct(value, value);
        value = square;
        square = new SupportSourceCoefficient();
        square.Reset();
        square.AddProduct(value, value);
        value = square;
        square = new SupportSourceCoefficient();
        square.Reset();
        square.AddProduct(value, value);
        value = square;
        Assert.Equal(GeometrySign.Positive, value.Sign);
        var mixed = new SupportSourceCoefficient();
        mixed.Reset();
        mixed.AddScalar(1);
        mixed.Add(value, 1);
        mixed.AddScalar(-1);
        Assert.Equal(GeometrySign.Positive, mixed.Sign);
        mixed.Add(value, -1);
        Assert.Equal(GeometrySign.Zero, mixed.Sign);
    }

    public static IEnumerable<object[]> RotatedPolyhedra() => PhysicsBackendWorlds.WithBackends(
        [[FootprintPartition.Boxes], [FootprintPartition.Hulls]]);

    [Theory, MemberData(nameof(RotatedPolyhedra))]
    [Trait("Category", "PhysicsParity")]
    public void RotatedPolyhedronFootprintMatchesExactOracle(FootprintPartition partition, bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        Vector3 half = new(2, 0.125f, 2);
        PhysicsShape shape = partition == FootprintPartition.Boxes ? new BoxShape(half) :
            new ConvexHullShape([new(-2, -0.125f, -2), new(2, -0.125f, -2), new(-2, 0.125f, -2), new(2, 0.125f, -2),
                new(-2, -0.125f, 2), new(2, -0.125f, 2), new(-2, 0.125f, 2), new(2, 0.125f, 2)]);
        var pose = new Pose(new(0, 0.125f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f));
        if (candidate) SupportFootprintSourceFixture.InstallPolyhedron(scene, shape, pose);
        else scene.Install(shape, pose);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var request = Request();
        if (!candidate)
            foreach (SupportPolygon polygon in CapturedPolygons(scene, request))
            {
                double y = scene.Faces.Single(f => f.ElementId == polygon.ElementId).Normal.Y;
                Assert.Equal(y > 0 ? GeometrySign.Positive : y < 0 ? GeometrySign.Negative : GeometrySign.Zero,
                    polygon.SourcePredicates.NormalComponent(polygon, 1));
            }
        CheckQueryOracle(scene, request, Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins), members, joins);
        if (!candidate) AssertSourceFallbacks();
    }

    public static IEnumerable<object[]> RotatedMeshPositions() => PhysicsBackendWorlds.WithBackends([[0f], [0.05f]]);

    [Theory, MemberData(nameof(RotatedMeshPositions)), Trait("Category", "PhysicsParity")]
    public void RotatedObliqueEdgeCrossesDiscRim(float x, bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        var mesh = new TriangleMeshShape([new(-0.375f, 0, -0.25f), new(0.375f, 0, 0.25f), new(0.375f, 0, -0.25f)], [0, 2, 1]);
        var pose = new Pose(new(x, 0.125f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f));
        if (candidate) SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, pose);
        else scene.Install(mesh, pose);
        var request = Request(x: x);
        if (!candidate)
            foreach (SupportPolygon polygon in CapturedMesh(scene, request))
            {
                OracleFace face = scene.Faces.Single(f => f.ElementId == polygon.ElementId);
                CheckMaximum(Measure(polygon, request), SupportFootprintOracle.Polygon(face, request)!);
            }
        SupportQueryDiagnostics.Reset();
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        CheckQueryOracle(scene, request, Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins), members, joins);
        if (!candidate) AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RotatedUphillPointOnObliqueEdgeMatchesExactOracle(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        // The gradient (3,4) points at (3s,4s) on the radius-5s disc. The same closed edge
        // holds that maximum. Exact source expansion must retain the radical equality.
        float s = candidate ? 16385f / 65536f : 262145f / 1048576f;
        using var scene = new SupportFootprintScene(candidate);
        Vector3 Local(float x, float z) => new(3 * x + 4 * z, z, x);
        Vector3[] triangle = [Local(-s, 7 * s), Local(7 * s, s), Local(-8 * s, -8 * s)];
        int[] indices = [0, 2, 1];
        var pose = new Pose(Vector3.Zero, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f));
        var request = Request(radius: 5 * s, upper: 7);
        if (candidate)
        {
            CheckLatticeTriangle(scene, triangle, indices, pose, request, 16);
            return;
        }
        scene.Install(new TriangleMeshShape(triangle, indices), pose);
        var polygon = Assert.Single(CapturedMesh(scene, request));
        CheckMaximum(Measure(polygon, request), SupportFootprintOracle.Polygon(Assert.Single(scene.Faces), request)!);
        AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void GeneralInstalledRotationKeepsSharedDiagonalCorrelation(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        var mesh = new TriangleMeshShape([new(-2, 0, -2), new(2, 0, -2), new(2, 0, 2), new(-2, 0, 2)],
            [0, 1, 2, 0, 2, 3]);
        var pose = new Pose(new(0, 0.125f, 0), Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.65f));
        if (candidate) SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, pose);
        else scene.Install(mesh, pose);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var request = Request();
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        if (!candidate) AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RotatedObliqueTangentRetainsClosedDiscWitness(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        // The tangent point (3s,4s) has radius 5s. The edge direction (-4s,3s) is perpendicular.
        // This binary32 s makes every installed vertex and the radius exact, while the fourth-degree
        // discriminant needs more than binary64 precision. The pose cycles local axes exactly.
        float s = candidate ? 32769f / 131072f : 1048577f / 4194304f;
        using var scene = new SupportFootprintScene(candidate);
        Vector3 Local(float x, float z) => new(0, z, x);
        Vector3[] triangle = [Local(-s, 7 * s), Local(7 * s, s), Local(8 * s, 8 * s)];
        int[] indices = [0, 1, 2];
        var pose = new Pose(new(0, 0.125f, 0), new Quaternion(0.5f, 0.5f, 0.5f, 0.5f));
        var request = Request(radius: 5 * s);
        if (candidate)
        {
            var source = CheckLatticeTriangle(scene, triangle, indices, pose, request, 17);
            Assert.Equal(GeometrySign.Zero, source.SourcePredicates.EdgeDiscriminant(source, 2,
                FeaturePoint.Exact(Vector3.Zero), FeatureNumber.Exact(request.Radius)));
            return;
        }
        scene.Install(new TriangleMeshShape(triangle, indices), pose);
        var polygon = Assert.Single(CapturedMesh(scene, request));
        var axis = FeaturePoint.Exact(Vector3.Zero);
        var radius = FeatureNumber.Exact(request.Radius);
        Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.EdgeDiscriminant(polygon, 2, axis, radius));
        CheckMaximum(Measure(polygon, request), SupportFootprintOracle.Polygon(Assert.Single(scene.Faces), request)!);
        Assert.Equal(GeometrySign.Positive, SupportFootprintProposalGeometry.Lowest(polygon, request.FootProposal, out var lowest));
        ContainsReference(lowest, SupportFootprintExactOracle.Contact(Assert.Single(scene.Faces), request.FootProposal)!.Value);
        AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RotatedCircleEndpointsKeepBothClosedRootOrders(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        float s = candidate ? 32769f / 131072f : 1048577f / 4194304f;
        using var scene = new SupportFootprintScene(candidate);
        Vector3 Local(float x, float z) => new(0, z, x);
        Vector3[] triangle = [Local(3 * s, 4 * s), Local(-3 * s, 4 * s), Local(-8 * s, -8 * s)];
        int[] indices = [0, 1, 2];
        var pose = new Pose(new(0, 0.125f, 0), new Quaternion(0.5f, 0.5f, 0.5f, 0.5f));
        var request = Request(radius: 5 * s);
        if (candidate)
        {
            CheckCircleRoots(CheckLatticeTriangle(scene, triangle, indices, pose, request, 17), request.Radius);
            return;
        }
        scene.Install(new TriangleMeshShape(triangle, indices), pose);
        var polygon = Assert.Single(CapturedMesh(scene, request));
        CheckCircleRoots(polygon, request.Radius);
        CheckMaximum(Measure(polygon, request), SupportFootprintOracle.Polygon(Assert.Single(scene.Faces), request)!);
        AssertSourceFallbacks();
    }

    static void CheckCircleRoots(SupportPolygon polygon, float queryRadius)
    {
        var axis = FeaturePoint.Exact(Vector3.Zero);
        var radius = FeatureNumber.Exact(queryRadius);
        Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.EdgeRoot(polygon, 2, axis, radius, -1, high: false));
        Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.EdgeRoot(polygon, 2, axis, radius, 1, high: true));
        Assert.Equal(GeometrySign.Positive, polygon.SourcePredicates.EdgeOtherRoot(polygon, 2, axis, false, high: false));
        Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.EdgeOtherRoot(polygon, 2, axis, false, high: true));
    }

    [Fact]
    public void InstalledRepresentedCoefficientBoundaryIsExactlyOnTheDisc()
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        var represented = InstalledPoseOracle.Represented(rotation);
        float radius = represented.X.X.AsSingle();
        using var scene = new SupportFootprintScene(candidate: false);
        scene.Install(new TriangleMeshShape([new(1, 0, 0), new(1.125f, 0, -0.125f), new(1.125f, 0, 0.125f)],
            [0, 1, 2]), new(Vector3.Zero, rotation));
        var request = Request(radius: radius, upper: 1);
        var polygon = Assert.Single(CapturedMesh(scene, request));
        Assert.Equal(InstalledPoseOracle.R.Zero, represented.X.X.Square() - InstalledPoseOracle.R.From(radius).Square());
        Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.VertexDisc(polygon, 0,
            FeaturePoint.Exact(Vector3.Zero), FeatureNumber.Exact(radius)));
        using var lease = scene.AcquireQueryReadLease();
        var members = MemberSentinels(256);
        var before = (SupportFootprintMember[])members.Clone();
        var joins = Enumerable.Repeat(73UL, 1024).ToArray();
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.True(Assert.Single(members.Take(result.Members)).HasDiscMaximum);
        Assert.Equal(before.Skip(result.Members), members.Skip(result.Members));
        Assert.All(joins.Skip(result.Members * result.JoinWordsPerRow), word => Assert.Equal(73UL, word));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmRotatedSourceFallbackAllocatesNothing(bool general)
    {
        using var scene = new SupportFootprintScene();
        Vector3 Local(float x, float z) => new(x, general ? 0.25f * x + 0.125f * z : 0, z);
        Quaternion rotation = general ? Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.65f) :
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        scene.Install(new TriangleMeshShape([Local(-2, -2), Local(2, -2), Local(2, 2), Local(-2, 2)],
            [0, 1, 2, 0, 2, 3]), new(new(0, 0.125f, 0), rotation));
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var request = Request();
        var capability = Capability(scene.Physics);
        SupportQueryDiagnostics.Enable(true);
        try
        {
            using var region = SupportAllocationRegion.Start();
            long coldBefore = GC.GetAllocatedBytesForCurrentThread();
            var cold = capability.QuerySupportFootprint(lease, request, members, joins);
            long coldBytes = GC.GetAllocatedBytesForCurrentThread() - coldBefore;
            Assert.Equal(CapsuleFeatureStatus.Complete, cold.Status);
            SupportQueryDiagnostics.Reset();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var result = capability.QuerySupportFootprint(lease, request, members, joins);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            region.Dispose();
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(0, bytes);
            Assert.True(SupportQueryDiagnostics.Snapshot().ExactFallbacks > 0);
            long? payload = scene.Physics is BepuPhysicsWorld control
                ? SupportCostScratch.Visit(FootprintScratch(control), new HashSet<object>(ReferenceEqualityComparer.Instance))
                : null;
            _output.WriteLine($"Rotated source fallback general={general} coldBytes={coldBytes} warmBytes={bytes} scratchPayloadBytes={payload} exactFallbacks={SupportQueryDiagnostics.Snapshot().ExactFallbacks}");
        }
        finally { SupportQueryDiagnostics.Enable(false); }
    }

    [Fact]
    public void WarmSourceStrataAllocateNothing()
    {
        using var diagnostics = new SourceDiagnosticScope();
        float s = 262145f / 1048576f;
        using var scene = new SupportFootprintScene(candidate: false);
        Vector3 Local(float x, float z) => new(3 * x + 4 * z, z, x);
        scene.Install(new TriangleMeshShape([Local(-s, 7 * s), Local(7 * s, s), Local(-8 * s, -8 * s)],
            [0, 2, 1]), new(Vector3.Zero, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f)));
        var request = Request(radius: 5 * s, upper: 7);
        var polygon = Assert.Single(CapturedMesh(scene, request));
        Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out _));
        Assert.Equal(GeometrySign.Positive, SupportFootprintProposalGeometry.Lowest(polygon, request.FootProposal, out _));
        SupportQueryDiagnostics.Reset();
        GeometrySign footprint = default, contact = default;
        long bytes = AllocationMeasurement.Measure(nameof(WarmSourceStrataAllocateNothing), () =>
        {
            footprint = SupportFootprintPolygon.Measure(polygon, request, out _);
            contact = SupportFootprintProposalGeometry.Lowest(polygon, request.FootProposal, out _);
        });
        Assert.Equal(GeometrySign.Positive, footprint);
        Assert.Equal(GeometrySign.Positive, contact);
        Assert.Equal(0, bytes);
        _output.WriteLine($"Point-map source strata warmBytes={bytes}");
        AssertSourceFallbacks();
    }

    static SupportPolygon CheckLatticeTriangle(SupportFootprintScene scene, Vector3[] triangle, int[] winding,
        Pose pose, SupportFootprintRequest request, int fractionBits)
    {
        Vector3 min = Vector3.Min(triangle[0], Vector3.Min(triangle[1], triangle[2]));
        Vector3 max = Vector3.Max(triangle[0], Vector3.Max(triangle[1], triangle[2]));
        // A distant triangle fixes the codec scale without entering the footprint column.
        float extent = MathF.ScaleB((1 << 21) - 1, -fractionBits);
        Vector3 corner = new(max.X == min.X ? min.X : min.X + extent, min.Y + extent, min.Z + extent);
        float side = MathF.ScaleB(1, 10 - fractionBits);
        var mesh = new TriangleMeshShape([.. triangle, corner, corner - new Vector3(0, side, 0),
            corner - new Vector3(0, 0, side)], [.. winding, 3, 4, 5]);
        var vertices = SupportNeighborhoodOracle.FixtureFaces(default, mesh, pose, InstalledPoseOracle.Represented(pose.Orientation));
        var owner = SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, pose);
        foreach (var face in scene.Faces)
        {
            var expected = vertices[face.ElementId].ExactVertices!;
            var actual = face.ExactVertices!;
            Assert.Equal(3, actual.Length);
            Assert.Contains(Enumerable.Range(0, 3), shift => Enumerable.Range(0, 3).All(i =>
                actual[i] == expected[(i + shift) % 3]));
        }
        Assert.Null(SupportFootprintOracle.Polygon(vertices[1], request));
        var expectedMember = SupportFootprintOracle.Polygon(vertices[0], request);
        Assert.NotNull(expectedMember);
        Assert.True(expectedMember.HasDiscMaximum);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        var contact = Assert.Single(members.Take(result.Members));
        Assert.Equal(owner, contact.Static);
        Assert.Equal(0, contact.ElementId);
        Vector3[] local = [triangle[winding[0]], triangle[winding[2]], triangle[winding[1]]];
        var map = SupportFootprintSourceFixture.Map(pose);
        var polygon = new SupportPolygon();
        polygon.Begin(owner, 0, 3);
        polygon.BeginSource(map);
        for (int i = 0; i < local.Length; i++)
        {
            polygon.SetSource(i, local[i]);
            polygon.Set(i, map.Point(local[i], true), map.Edge(local[i], local[(i + 1) % local.Length], true));
        }
        polygon.Finish(FeaturePoint.Cross(map.Edge(local[0], local[1], true), map.Edge(local[0], local[2], true), true));
        return polygon;
    }

    static List<SupportPolygon> CapturedMesh(SupportFootprintScene scene, SupportFootprintRequest request)
    {
        var owner = scene.Faces[0].Static;
        var entry = HandlesOf(scene.World)[owner.Value];
        var simulation = SimulationOf(scene.World);
        simulation.Statics.GetDescription(entry.Handle, out var description);
        Assert.True(SupportFootprintBounds.TryCreate(request, out var bounds));
        var polygons = new List<SupportPolygon>();
        Assert.Equal(CapsuleFeatureStatus.Complete, SupportNeighborhoodMesh.Polygons(simulation, description.Shape,
            description.Pose, owner, bounds, [], new SupportPolygonPool(), polygons));
        Assert.NotEmpty(polygons);
        return polygons;
    }
}
