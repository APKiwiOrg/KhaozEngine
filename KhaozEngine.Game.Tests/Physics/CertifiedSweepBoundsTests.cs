using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedSweepBoundsTests
{
    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(BepuCertifiedCapsuleSweepTests.SweepBackends), MemberType = typeof(BepuCertifiedCapsuleSweepTests))]
    public void RotatedBoxFarBoundsAndExcludedUnsupportedSelectionAreIndependent(bool jolt)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        world.AddStatic(new BoxShape(new(0.5f)), new Pose(new(100, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f)));
        BepuCertifiedCapsuleSweepTests.Clear(BepuCertifiedCapsuleSweepTests.Read(world), 4);
        // A 257-face hull stays unsupported under GS-3 as more leaf families are admitted.
        StaticHandle hull = BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.At(new(100, 0, 0)));
        Refused(BepuCertifiedCapsuleSweepTests.Read(world));
        using (var view = world.CreateQueryViewExcludingStatics([hull]))
            BepuCertifiedCapsuleSweepTests.Clear(BepuCertifiedCapsuleSweepTests.Read(view), 4);
        if (world is not BepuPhysicsWorld bepu) return;

        Mutate(bepu, simulation =>
        {
            var native = Static(bepu, hull);
            int index = simulation.Statics[simulation.Statics.HandleToIndex[native.Handle.Value]].BroadPhaseIndex;
            simulation.BroadPhase.UpdateStaticBounds(index, new(float.NaN), new(101));
        }, hull.Value);
        Refused(Read(bepu, new(-2, 0, 0), new(4, 0, 0), exclusions: [hull]));
    }

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(BepuCertifiedCapsuleSweepTests.SweepBackends), MemberType = typeof(BepuCertifiedCapsuleSweepTests))]
    public void LargeAuthoredHullPreservesSolidQueries(bool jolt)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        StaticHandle body = BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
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
    [Theory]
    [MemberData(nameof(BepuCertifiedCapsuleSweepTests.SweepBackends), MemberType = typeof(BepuCertifiedCapsuleSweepTests))]
    public void LargeAuthoredHullReportsInsideRayInBothDirections(bool jolt)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        StaticHandle body = BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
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
    [Theory]
    [MemberData(nameof(BepuCertifiedCapsuleSweepTests.SweepBackends), MemberType = typeof(BepuCertifiedCapsuleSweepTests))]
    public void ScaledOverCapHullPreservesSelectionWideRefusal(bool jolt)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        var shape = PhysicsShapeScale.Uniform(OverFaceCapHull(), 0.125f);
        var hull = world.AddStatic(shape, Pose.At(new(100, 0, 0)));

        Refused(BepuCertifiedCapsuleSweepTests.Read(world, Pose.Identity));
        using var excluded = world.CreateQueryViewExcludingStatics([hull]);
        BepuCertifiedCapsuleSweepTests.Clear(BepuCertifiedCapsuleSweepTests.Read(excluded, Pose.Identity), 4);
    }

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(BepuCertifiedCapsuleSweepTests.SweepBackends), MemberType = typeof(BepuCertifiedCapsuleSweepTests))]
    public void LargeAuthoredHullRequiresPositiveDepthForPenetration(bool jolt)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
        var capsule = new CapsuleShape(0.25f, 0.5f);

        Assert.False(world.ComputePenetration(capsule, Pose.At(new(1.25f, 0, 0)), out Vector3 tangent));
        Assert.Equal(Vector3.Zero, tangent);
        Assert.True(world.ComputePenetration(capsule, Pose.At(new(1.125f, 0, 0)), out Vector3 overlap));
        Assert.InRange(Vector3.Distance(overlap, new(0.125f, 0, 0)), 0, 0.001f);
    }

    public static TheoryData<bool, float, float> TouchingHullSweeps
    {
        get
        {
            var rows = new TheoryData<bool, float, float> { { false, 1, 0 }, { false, 1, 5 }, { false, -1, 5 } };
            if (PhysicsBackendWorlds.CandidateEnabled)
            {
                rows.Add(true, 1, 0);
                rows.Add(true, 1, 5);
                rows.Add(true, -1, 5);
            }
            return rows;
        }
    }

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TouchingHullSweeps))]
    public void LargeAuthoredHullSweepResolvesInitialCapContact(bool jolt, float directionX, float range)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        var hull = BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);

        const float tangentX = -1.25f;
        const float margin = 1f / 1024;
        const float distanceTolerance = 1f / 65536;
        var capsule = new CapsuleShape(0.25f, 0.5f);
        var direction = Vector3.UnitX * directionX;
        var start = Pose.At(new(jolt ? tangentX : tangentX + margin, 0, 0));
        Assert.True(world.SweepCapsule(capsule, start, direction, range, out SweepHit hit));
        Assert.Equal(hull, hit.Body);
        Assert.Equal(0f, hit.Distance);
        if (jolt) return;

        var separated = Pose.At(new(tangentX - margin, 0, 0));
        bool enters = range > 0 && directionX > 0;
        Assert.Equal(enters, world.SweepCapsule(capsule, separated, direction, range, out hit));
        if (enters)
        {
            Assert.Equal(hull, hit.Body);
            Assert.InRange(hit.Distance, margin - distanceTolerance, margin + distanceTolerance);
        }
    }

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TouchingHullSweeps))]
    public void LargeAuthoredHullSweepIncludesRimVertexTangency(bool jolt, float directionX, float range)
        => AssertRimTouch(jolt, directionX, range, new(1.375f, 8.75f, 0));

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TouchingHullSweeps))]
    public void LargeAuthoredHullSweepIncludesEdgeTangency(bool jolt, float directionX, float range)
        => AssertRimTouch(jolt, directionX, range, new(0, 8.875f, 0));

    public static TheoryData<bool, bool, bool> TranslatedRimCases
    {
        get
        {
            var rows = new TheoryData<bool, bool, bool>();
            foreach (bool jolt in PhysicsBackendWorlds.CandidateEnabled ? new[] { false, true } : new[] { false })
            {
                rows.Add(jolt, false, false);
                rows.Add(jolt, true, false);
                rows.Add(jolt, true, true);
            }
            return rows;
        }
    }

    [Trait("Category", "PhysicsParity")]
    [Theory]
    [MemberData(nameof(TranslatedRimCases))]
    public void TranslatedHullPreservesOneStepGapAndOverlap(bool jolt, bool overlaps, bool vertex)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        var hull = BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.At(new(0, -8, 0)));
        float y = vertex ? 0.75f : 0.875f;
        var pose = Pose.At(new(vertex ? 1.375f : 0, overlaps ? MathF.BitDecrement(y) : MathF.BitIncrement(y), 0));
        var capsule = new CapsuleShape(0.625f, 0.5f);
        bool penetrates = world.ComputePenetration(capsule, pose, out Vector3 mtv);
        // Bepu resolves both neighboring edge poses to a zero-distance sweep with no penetration.
        Assert.Equal(overlaps && (jolt || vertex), penetrates);
        if (penetrates)
        {
            Assert.True(mtv.Y > 0);
            if (vertex) Assert.True(mtv.X > 0);
            if (jolt)
            {
                double dx = vertex ? 0.375 : 0, dy = pose.Position.Y - 0.25;
                double separation = Math.Sqrt(dx * dx + dy * dy);
                double scale = (0.625 - separation) / separation;
                var expected = new Vector3((float)(dx * scale), (float)(dy * scale), 0);
                Assert.InRange(Vector3.Distance(mtv, expected), 0, expected.Length() * 1e-5f);
            }
        }
        else Assert.Equal(Vector3.Zero, mtv);
        foreach (float travel in new[] { 0f, -5f, 5f })
        {
            bool swept = world.SweepCapsule(capsule, pose, travel < 0 ? -Vector3.UnitX : Vector3.UnitX,
                MathF.Abs(travel), out SweepHit hit);
            Assert.Equal(overlaps || !jolt, swept);
            if (swept)
            {
                Assert.Equal(hull, hit.Body);
                Assert.Equal(0f, hit.Distance);
                if (jolt) Assert.Equal(new Vector3(vertex ? 1 : 0, 0, 0), hit.Point);
            }
        }
    }

    private static void AssertRimTouch(bool jolt, float directionX, float range, Vector3 center)
    {
        using var world = BepuCertifiedCapsuleSweepTests.CreateSweepWorld(jolt);
        var hull = BepuCertifiedCapsuleSweepTests.InstallOverFaceCapHull(world, Pose.Identity);
        Assert.True(world.SweepCapsule(new CapsuleShape(0.625f, 0.5f), Pose.At(center),
            Vector3.UnitX * directionX, range, out SweepHit hit));
        Assert.Equal(hull, hit.Body);
        Assert.Equal(0f, hit.Distance);
    }

    [Fact]
    public void RotatedBoxInwardBoundsAreRepairedBeforeEvidencePublication()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        for (int i = 0; i < 4; i++)
            world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(10 + i * 2, 0, 0)));
        var rotation = new Quaternion(0.5f, 0.5f, 0.5f, 0.5f);
        var box = new BoxShape(new(0.5f, 0.25f, 0.125f));
        StaticHandle handle = Install(world, box, new Pose(Vector3.Zero, rotation), (simulation, native) =>
        {
            int index = simulation.Statics[simulation.Statics.HandleToIndex[native.Value]].BroadPhaseIndex;
            simulation.BroadPhase.UpdateStaticBounds(index, new(MathF.BitIncrement(-0.125f), -0.5f, -0.25f), new(0.125f, 0.5f, 0.25f));
        });
        var native = Static(world, handle);
        var sim = Sim(world);
        int broad = sim.Statics[sim.Statics.HandleToIndex[native.Handle.Value]].BroadPhaseIndex;
        var leaf = sim.BroadPhase.StaticTree.Leaves[broad];
        var node = sim.BroadPhase.StaticTree.Nodes[leaf.NodeIndex];
        var bound = leaf.ChildIndex == 0 ? node.A : node.B;
        Assert.True(bound.Min.X <= -0.125f);
        Assert.True(CapsuleTreePreflight.TryValidate(sim.BroadPhase.StaticTree, new(-3), new(3),
            8192, 4096, 128, out _, out _, out _));
        HitContains(Read(world, new(-0.375f, 0, 0), Vector3.Zero), 0, 0);

        int damagedNode = -1;
        BepuPhysics.Trees.Metanode saved = default;
        Install(world, box, new Pose(new(2, 0, 0), rotation), (simulation, added) =>
        {
            int index = simulation.Statics[simulation.Statics.HandleToIndex[added.Value]].BroadPhaseIndex;
            damagedNode = simulation.BroadPhase.StaticTree.Leaves[index].NodeIndex;
            saved = simulation.BroadPhase.StaticTree.Metanodes[damagedNode];
            Assert.True(saved.Parent >= 0);
            simulation.BroadPhase.StaticTree.Metanodes[damagedNode].IndexInParent = 2;
        });
        // Restore structure, but do not manufacture the failed transaction's missing certificate.
        sim.BroadPhase.StaticTree.Metanodes[damagedNode] = saved;
        Refused(Read(world, new(-2, 0, 0), new(4, 0, 0)));
        world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(30, 0, 0)));
        Refused(Read(world, new(-2, 0, 0), new(4, 0, 0)));
    }

    [Fact]
    public void OperationalRoundingBoundIncludesTheEntireAxisAtEveryPathScale()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        var pose = new Pose(new(0.28660256f, 0.2f, 0), new(0, 0, 0.5f, 0.8660254f));
        StaticHandle handle = world.AddStatic(new BoxShape(new(0.125f)), pose);
        var captured = world.InstalledSweepStaticsForTests;
        var native = Static(world, handle);
        Sim(world).Statics.GetDescription(native.Handle, out var installed);
        Assert.True(CapsuleSweepGeometry.TryReadLeaf(Sim(world).Shapes, native.Shape, installed.Pose, captured[handle.Value]!, 0, out var leaf));
        var map = InstalledPoseOracle.Represented(pose.Orientation).Transpose;
        var translation = InstalledPoseOracle.V.From(pose.Position);
        var axis = map.Apply(InstalledPoseOracle.V.UnitY);
        foreach (float scale in new[] { 0f, 1f / 1024, 1f, 1024f })
        {
            Vector3 centre = pose.Position + new Vector3(-2, 1, 0.5f) * scale, delta = new Vector3(4, -1, 0) * scale;
            const float half = 0.59999996f;
            Assert.True(InstalledSweepBounds.TryOperationalError(leaf, centre, delta, half, out double error));
            var bound = InstalledPoseOracle.R.From(error);
            foreach (var fraction in new[] { InstalledPoseOracle.R.Zero, new InstalledPoseOracle.R(1, 3), InstalledPoseOracle.R.One })
                foreach (float s in new[] { -half, 0, half })
                {
                    var point = InstalledPoseOracle.V.From(centre) + InstalledPoseOracle.V.From(delta) * fraction;
                    var offset = point - translation;
                    var roundedOffset = new InstalledPoseOracle.V(InstalledPoseOracle.Single(offset.X), InstalledPoseOracle.Single(offset.Y), InstalledPoseOracle.Single(offset.Z));
                    var rounded = InstalledPoseOracle.RoundedPoint(map, InstalledPoseOracle.V.From(Vector3.Zero), roundedOffset);
                    var h = InstalledPoseOracle.R.From(s);
                    var result = new InstalledPoseOracle.V(
                        InstalledPoseOracle.Single(rounded.X + InstalledPoseOracle.Single(axis.X * h)),
                        InstalledPoseOracle.Single(rounded.Y + InstalledPoseOracle.Single(axis.Y * h)),
                        InstalledPoseOracle.Single(rounded.Z + InstalledPoseOracle.Single(axis.Z * h)));
                    var expected = map.Apply(offset) + axis * h;
                    var difference = result - expected;
                    Assert.True(difference.X >= -bound && difference.X <= bound);
                    Assert.True(difference.Y >= -bound && difference.Y <= bound);
                    Assert.True(difference.Z >= -bound && difference.Z <= bound);
                }
        }
    }
}
