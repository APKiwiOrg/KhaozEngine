using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Locomotion.Contacts;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Physics.SupportNeighborhoodTests;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportNeighborhoodDenseMeshTests(ITestOutputHelper output)
{
    const float Band = 0.0001f;
    static readonly CapsuleShape AxisProbe = new(0.01f, 0.01f);
    static readonly CapsuleShape FootProbe = new(0.2f, 0.01f);

    [Fact, Trait("Category", "Native")]
    public void LargeMeshQueryReadsOnlyNearbyTriangles()
    {
        var random = new Random(4438);
        var vertices = Heightfield(random, 100, 0.2f, 0.05f);
        vertices.AddRange([new(100, 0, 0), new(101, 0, 0), new(100, 0, 1)]);
        using var scene = new Scene(JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero }));
        var world = (JoltPhysicsWorld)scene.World;
        StaticHandle mesh = AddMesh(world, vertices);
        var faces = JoltFootprintOracle.CapturePolyhedra(world, mesh, null).Select(captured => captured.Face).ToArray();
        Assert.Equal(20_001, faces.Length);

        var candidates = new int[6];
        for (int sample = 0; sample < candidates.Length; sample++)
        {
            CapsuleShape probe = sample % 2 == 0 ? AxisProbe : FootProbe;
            OracleFace face = faces[random.Next(20_000)];
            Pose pose = Against(random, face, probe, out double gap);
            int collected = 0;
            var prior = SupportNeighborhoodMeshCapture.ExchangeCandidateObserver(count => collected += count);
            Query query;
            try { query = scene.Query(world, pose, probe: probe); }
            finally { SupportNeighborhoodMeshCapture.ExchangeCandidateObserver(prior); }
            candidates[sample] = collected;

            Assert.Equal(CapsuleFeatureStatus.Complete, query.Result.Status);
            (OracleVector lower, OracleVector upper) = Segment(pose);
            SupportNeighborhoodOracle.AssertMatches(query.Elements, faces, lower, upper, probe.Radius, Band);
            if (gap <= Band - SupportNeighborhoodOracle.Geometry)
                Assert.True(SupportNeighborhoodOracle.IndexOf(query.Elements, face) >= 0);
        }
        output.WriteLine($"Mesh candidates by probe: {string.Join(", ", candidates)}");
        Assert.All(candidates, count => Assert.InRange(count, 1, 32));
    }

    [Fact, Trait("Category", "Native")]
    public void ExactReachIncludesTheTriangleAtTheClosedBoundary()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        StaticHandle mesh = AddMesh(world, [new(-1, 0, -1), new(1, 0, -1), new(-1, 0, 1),
            new(8, 0, -1), new(10, 0, -1), new(8, 0, 1)]);
        using var lease = world.AcquireQueryReadLease();
        SupportElement[] elements = new SupportElement[2];
        ulong[] joins = new ulong[2];

        var result = world.QuerySupportNeighborhood(lease, new CapsuleShape(0.25f, 0),
            Pose.At(new(-0.5f, 0.2578125f, -0.5f)), 0.0078125f, elements, joins);

        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        world.AssertNeighborhoodCurrent(result, lease);
        SupportElement boundary = Assert.Single(elements[..result.Elements]);
        Assert.Equal(mesh, boundary.Static);
        Assert.Equal(0, boundary.ElementId);
    }

    [Fact, Trait("Category", "Native")]
    public void DenseReachableTrianglesRefuseWithoutWritingTheNeighborhood()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var vertices = new List<Vector3>();
        for (int i = 0; i < 4097; i++)
        {
            var corner = new Vector3((i % 65 - 32) / 1024f, 0, (i / 65 - 32) / 1024f);
            vertices.AddRange([corner, corner + Vector3.UnitX / 16, corner + Vector3.UnitZ / 16]);
        }
        AddMesh(world, vertices);

        AssertAtomicRefusal(world, Lowest(0, 0.025, 0), CapsuleFeatureStatus.Unresolved);
    }

    [Fact, Trait("Category", "Native")]
    public void OutOfDomainTriangleInASelectedMeshRefusesAtomically()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        AddMesh(world, [new(-1, 0, -1), new(1, 0, -1), new(-1, 0, 1),
            new(3000, 0, 0), new(3001, 0, 0), new(3000, 0, 1)]);

        AssertAtomicRefusal(world, Lowest(-0.5, FootProbe.Radius, -0.5), CapsuleFeatureStatus.Unsupported);
    }

    static void AssertAtomicRefusal(JoltPhysicsWorld world, Pose pose, CapsuleFeatureStatus expected)
    {
        using var lease = world.AcquireQueryReadLease();
        SupportElement[] elements = [new(new StaticHandle(900), SupportElementKind.Tangent, 77,
            Vector3.UnitX, 0.125f, Vector3.UnitZ, 0.25f, -9, 9)];
        SupportElement originalElement = elements[0];
        const ulong originalJoin = 0xA5A5_0000_0000_0000UL;
        ulong[] joins = [originalJoin];

        var result = world.QuerySupportNeighborhood(lease, FootProbe, pose, Band, elements, joins);

        Assert.Equal(SupportNeighborhoodResult.Refused(expected), result);
        Assert.Equal(originalElement, elements[0]);
        Assert.Equal(originalJoin, joins[0]);
    }

    static StaticHandle AddMesh(JoltPhysicsWorld world, List<Vector3> vertices) =>
        world.AddStatic(new TriangleMeshShape([.. vertices], [.. Enumerable.Range(0, vertices.Count)]), Pose.Identity);

    static List<Vector3> Heightfield(Random random, int cells, float spacing, float amplitude)
    {
        var heights = new float[cells + 1, cells + 1];
        for (int i = 0; i <= cells; i++)
            for (int j = 0; j <= cells; j++) heights[i, j] = amplitude * Signed(random);
        Vector3 Corner(int i, int j) => new((i - cells / 2f) * spacing, heights[i, j], (j - cells / 2f) * spacing);
        var vertices = new List<Vector3>();
        for (int i = 0; i < cells; i++)
            for (int j = 0; j < cells; j++)
                vertices.AddRange(FootSupportScene.Quad(Corner(i, j), Corner(i + 1, j), Corner(i, j + 1),
                    Corner(i + 1, j + 1)));
        return vertices;
    }

    static Pose Against(Random random, OracleFace face, CapsuleShape probe, out double gap)
    {
        OracleVector target = SurfacePoint(random, face);
        OracleVector tilt = new OracleVector(Signed(random), Signed(random), Signed(random)) * 0.7;
        OracleVector outward = (face.Normal + tilt).Unit;
        if (OracleVector.Dot(outward, face.Normal) < 0.2) outward = face.Normal;
        gap = Between(random, -Band, 3 * Band);
        OracleVector anchor = target + outward * (probe.Radius + gap);
        return face.Normal.Y >= 0 ? Lowest(anchor.X, anchor.Y, anchor.Z)
            : Lowest(anchor.X, anchor.Y - probe.Length, anchor.Z);
    }
}
