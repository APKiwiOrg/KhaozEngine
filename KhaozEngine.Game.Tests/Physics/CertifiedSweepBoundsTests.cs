using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedSweepBoundsTests
{
    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void RotatedBoxFarBoundsAndExcludedUnsupportedSelectionAreIndependent()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new BoxShape(new(0.5f)), new Pose(new(100, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f)));
        CertifiedCapsuleSweepTests.Clear(CertifiedCapsuleSweepTests.Read(world), 4);
        // A 257-face hull stays unsupported under GS-3 as more leaf families are admitted.
        StaticHandle hull = CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.At(new(100, 0, 0)));
        Refused(CertifiedCapsuleSweepTests.Read(world));
        using (var view = world.CreateQueryViewExcludingStatics([hull]))
            CertifiedCapsuleSweepTests.Clear(CertifiedCapsuleSweepTests.Read(view), 4);
    }

    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void LargeAuthoredHullPreservesSolidQueries()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle body = CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
        var outside = new Vector3(-3, 0.25f, 0.125f);
        var inside = new Vector3(-0.75f, 0.25f, 0.125f);
        var probe = new CapsuleShape(0.25f, 0.5f);

        Assert.True(world.Raycast(outside, Vector3.UnitX, 5, out RayHit entry));
        Assert.Equal(body, entry.Body);
        Assert.InRange(entry.Distance, 1.999f, 2.001f);
        Assert.InRange(Vector3.Dot(entry.Normal, -Vector3.UnitX), 0.999f, 1.001f);

        Assert.True(world.Raycast(inside, Vector3.UnitX, 5, out RayHit initial));
        Assert.Equal(body, initial.Body);
        Assert.Equal(0f, initial.Distance);
        Assert.Equal(inside, initial.Point);

        Assert.True(world.SweepCapsule(probe, Pose.At(outside), Vector3.UnitX, 5, out SweepHit sweep));
        Assert.Equal(body, sweep.Body);
        Assert.InRange(sweep.Distance, 1.749f, 1.751f);
        Assert.InRange(Vector3.Dot(sweep.Normal, -Vector3.UnitX), 0.999f, 1.001f);

        Assert.True(world.ComputePenetration(probe, Pose.At(inside), out Vector3 penetration));
        Assert.InRange(Vector3.Distance(penetration, new(-0.5f, 0, 0)), 0f, 0.001f);

        foreach (float range in new[] { 0f, 5f })
        {
            Assert.True(world.SweepCapsule(probe, Pose.At(inside), -Vector3.UnitX, range, out SweepHit initialSweep));
            Assert.Equal(body, initialSweep.Body);
            Assert.Equal(0f, initialSweep.Distance);
        }

        world.Step(1f / 60f);
        if (world is JoltPhysicsWorld candidate)
        {
            var leaf = Assert.Single(candidate.ReadCompletedLeafBounds().ToArray());
            var manifest = Assert.Single(candidate.CopyShapeManifest(leaf.shape));
            Assert.Equal(0u, leaf.leaf_id);
            Assert.Equal(257u, manifest.feature_count);
            var faces = candidate.CopyShapeFaces(leaf.shape);
            Assert.Equal(257, faces.Length);
            Assert.All(faces, face => Assert.True(face.leaf_id == 0 && face.vertex_count is 4 or 255));
        }
    }

    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void LargeAuthoredHullReportsInsideRayInBothDirections()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle body = CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
        // The radial coordinates of prism vertex 43 scaled inward by one binary32 step from one.
        var origin = new Vector3(0, 3.9143424f, 6.976956f);
        using (var excluded = world.CreateQueryViewExcludingStatics([body]))
        {
            foreach (Vector3 direction in new[] { Vector3.UnitX, -Vector3.UnitX })
            {
                Assert.True(world.Raycast(origin, direction, 5, out RayHit hit));
                Assert.Equal(body, hit.Body);
                Assert.Equal(0f, hit.Distance);
                Assert.Equal(origin, hit.Point);
                Assert.False(excluded.Raycast(origin, direction, 5, out _));
            }
        }

        world.RemoveStatic(body);
        Assert.False(world.Raycast(origin, Vector3.UnitX, 5, out _));
    }

    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void ScaledOverCapHullPreservesSelectionWideRefusal()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var shape = PhysicsShapeScale.Uniform(OverFaceCapHull(), 0.125f);
        var hull = world.AddStatic(shape, Pose.At(new(100, 0, 0)));

        Refused(CertifiedCapsuleSweepTests.Read(world, Pose.Identity));
        using var excluded = world.CreateQueryViewExcludingStatics([hull]);
        CertifiedCapsuleSweepTests.Clear(CertifiedCapsuleSweepTests.Read(excluded, Pose.Identity), 4);
    }

    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void LargeAuthoredHullRequiresPositiveDepthForPenetration()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
        var capsule = new CapsuleShape(0.25f, 0.5f);

        Assert.False(world.ComputePenetration(capsule, Pose.At(new(1.25f, 0, 0)), out Vector3 tangent));
        Assert.Equal(Vector3.Zero, tangent);
        Assert.True(world.ComputePenetration(capsule, Pose.At(new(1.125f, 0, 0)), out Vector3 overlap));
        Assert.InRange(Vector3.Distance(overlap, new(0.125f, 0, 0)), 0, 0.001f);
    }

    public static TheoryData<float, float> TouchingHullSweeps => new() { { 1, 0 }, { 1, 5 }, { -1, 5 } };

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TouchingHullSweeps))]
    public void LargeAuthoredHullSweepResolvesInitialCapContact(float directionX, float range)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var hull = CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);

        const float tangentX = -1.25f;
        var capsule = new CapsuleShape(0.25f, 0.5f);
        var direction = Vector3.UnitX * directionX;
        var start = Pose.At(new(tangentX, 0, 0));
        Assert.True(world.SweepCapsule(capsule, start, direction, range, out SweepHit hit));
        Assert.Equal(hull, hit.Body);
        Assert.Equal(0f, hit.Distance);
    }

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TouchingHullSweeps))]
    public void LargeAuthoredHullSweepIncludesRimVertexTangency(float directionX, float range)
        => AssertRimTouch(directionX, range, new(1.375f, 8.75f, 0));

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TouchingHullSweeps))]
    public void LargeAuthoredHullSweepIncludesEdgeTangency(float directionX, float range)
        => AssertRimTouch(directionX, range, new(0, 8.875f, 0));

    public static TheoryData<bool, bool> TranslatedRimCases => new() { { false, false }, { true, false }, { true, true } };

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TranslatedRimCases))]
    public void TranslatedHullPreservesOneStepGapAndOverlap(bool overlaps, bool vertex)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var hull = CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.At(new(0, -8, 0)));
        float y = vertex ? 0.75f : 0.875f;
        var pose = Pose.At(new(vertex ? 1.375f : 0, overlaps ? MathF.BitDecrement(y) : MathF.BitIncrement(y), 0));
        var capsule = new CapsuleShape(0.625f, 0.5f);
        bool penetrates = world.ComputePenetration(capsule, pose, out Vector3 mtv);
        Assert.Equal(overlaps, penetrates);
        if (penetrates)
        {
            Assert.True(mtv.Y > 0);
            if (vertex) Assert.True(mtv.X > 0);
            double dx = vertex ? 0.375 : 0, dy = pose.Position.Y - 0.25;
            double separation = Math.Sqrt(dx * dx + dy * dy);
            double scale = (0.625 - separation) / separation;
            var expected = new Vector3((float)(dx * scale), (float)(dy * scale), 0);
            Assert.InRange(Vector3.Distance(mtv, expected), 0, expected.Length() * 1e-5f);
        }
        else Assert.Equal(Vector3.Zero, mtv);
        foreach (float travel in new[] { 0f, -5f, 5f })
        {
            bool swept = world.SweepCapsule(capsule, pose, travel < 0 ? -Vector3.UnitX : Vector3.UnitX,
                MathF.Abs(travel), out SweepHit hit);
            Assert.Equal(overlaps, swept);
            if (swept)
            {
                Assert.Equal(hull, hit.Body);
                Assert.Equal(0f, hit.Distance);
                Assert.Equal(new Vector3(vertex ? 1 : 0, 0, 0), hit.Point);
            }
        }
    }

    private static void AssertRimTouch(float directionX, float range, Vector3 center)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var hull = CertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
        Assert.True(world.SweepCapsule(new CapsuleShape(0.625f, 0.5f), Pose.At(center),
            Vector3.UnitX * directionX, range, out SweepHit hit));
        Assert.Equal(hull, hit.Body);
        Assert.Equal(0f, hit.Distance);
    }
}
