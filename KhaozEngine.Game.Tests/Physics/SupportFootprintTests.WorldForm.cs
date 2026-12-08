using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using RigidPose = BepuPhysics.RigidPose;
using StaticDescription = BepuPhysics.StaticDescription;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Theory]
    [InlineData("flat box")]
    [InlineData("flat hull")]
    [InlineData("flat mesh")]
    [InlineData("rotated")]
    public void SharedMemberFactsMatchRecomputation(string name)
    {
        using var counters = new WorldFormCounters();
        using var scene = name == "rotated"
            ? new WorldFormScene(MixedWorld(), new(Vector2.Zero, 0, 0.2f, 0.4f, 0.4f, 0.7f))
            : new WorldFormScene(CostRows().Single(row => row.Name == name), useJolt: true);
        scene.Checked($"{name} represented geometry", out _);
        var request = FootSupport.DescribeFootprint(scene.Query);
        var sources = scene.JoltInstalledPolygons();
        Assert.NotEmpty(sources);
        foreach (SupportPolygon source in sources)
        {
            var face = new InstalledSupportWorldFace(source, []);
            InstalledSupportMemberFacts facts = face.MemberFacts;
            GeometryVector normalBounds = GeometryVectorOperations.Normalize(face.Normal.Bounds);
            AssertMemberFactInterval(normalBounds.X, facts.NormalBounds.X);
            AssertMemberFactInterval(normalBounds.Y, facts.NormalBounds.Y);
            AssertMemberFactInterval(normalBounds.Z, facts.NormalBounds.Z);
            AssertMemberFactOutput(GeometryVectorOperations.Publish(normalBounds), facts.PublishedNormal);
            AssertMemberFactOutput(GeometryVectorOperations.Publish(face.Vertices[0].Bounds), facts.PublishedPlane);
            AssertMemberFactNumber(SupportFootprintProposalGeometry.Root(FeaturePoint.Dot(face.Normal, face.Normal)),
                facts.ProposalNormalLength);
            var polygon = new SupportPolygon();
            polygon.BindRepresented(source.Static, face);
            foreach (float shift in new[] { 0f, 0.007f, -0.011f })
            {
                var moved = request with { Axis = request.Axis + new Vector2(shift, -shift) };
                polygon.BeginFootprintOperands(moved);
                var axis = FeaturePoint.Exact(new(moved.Axis.X, 0, moved.Axis.Y));
                SupportQueryDiagnostics.Reset();
                for (int i = 0; i < polygon.Edges.Length; i++)
                {
                    FeatureNumber actual = polygon.FootprintOperands(i, axis).LengthSquared;
                    FeatureNumber expected;
                    using (SupportReferenceEvaluation.Begin())
                        expected = polygon.FootprintOperands(i, axis, share: false).LengthSquared;
                    AssertMemberFactNumber(expected, actual);
                    AssertMemberFactNumber(expected, facts.ProjectedEdgeLengthsSquared[i]);
                }
                Assert.True(SharedMemberFactHits() > 0, $"{name} edge constants were recomputed.");
                SupportQueryDiagnostics.Reset();
                GeometrySign measured = SupportFootprintPolygon.Measure(polygon, moved, out var member);
                long measureHits = SharedMemberFactHits();
                GeometrySign reference;
                SupportFootprintMember expectedMember;
                using (SupportReferenceEvaluation.Begin())
                    reference = SupportFootprintPolygon.Measure(polygon, moved, out expectedMember);
                Assert.Equal(reference, measured);
                Assert.Equal(JsonSerializer.Serialize(expectedMember, new JsonSerializerOptions { IncludeFields = true }),
                    JsonSerializer.Serialize(member, new JsonSerializerOptions { IncludeFields = true }));
                if (measured == GeometrySign.Positive) Assert.True(measureHits >= 3);
                Assert.Equal(measureHits, SharedMemberFactHits());
                SupportQueryDiagnostics.Reset();
                GeometrySign proposal = SupportFootprintProposalGeometry.LowestExhaustive(polygon,
                    moved.FootProposal, out GeometryInterval lowest);
                long proposalHits = SharedMemberFactHits();
                GeometrySign expectedProposal;
                GeometryInterval expectedLowest;
                using (SupportReferenceEvaluation.Begin())
                    expectedProposal = SupportFootprintProposalGeometry.LowestExhaustive(polygon,
                        moved.FootProposal, out expectedLowest);
                Assert.Equal(expectedProposal, proposal);
                AssertMemberFactInterval(expectedLowest, lowest);
                Assert.Equal(proposalHits, SharedMemberFactHits());
            }
        }
    }

    [Fact]
    public void RepresentedHorizontalNormalKeepsEverySlopeQueryIndependent()
    {
        using var counters = new WorldFormCounters();
        var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var scene = new WorldFormScene(world, new(Vector2.Zero, 0, 0.2f, 0.4f, 0.4f, 0.7f));
        StaticHandle owner = world.AddStatic(new BoxShape(new(1, 0.2f, 1)),
            new(new(0, -0.1f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.37f)));
        Assert.Equal(SupportStatus.Walkable, scene.Find().Status);
        var source = JoltBoxPolygons(world, owner).Single(face => SupportFootprintPolygon.Orientation(face) == GeometrySign.Positive);
        var top = new InstalledSupportWorldFace(source, []);
        GeometryVector unadjusted = GeometryVectorOperations.Normalize(top.Normal.Bounds);
        Assert.Equal(GeometryInterval.Exact(1), unadjusted.Y);
        Assert.Equal(GeometryInterval.Exact(0), unadjusted.X);
        Assert.Equal(GeometryInterval.Exact(0), unadjusted.Z);
        var polygon = new SupportPolygon();
        polygon.BindRepresented(owner, top);
        foreach (float cosine in new[] { 1f, 0.7f, 1f })
        {
            var request = FootSupport.DescribeFootprint(scene.Query) with { CosMaxSlope = cosine };
            Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.NormalSlope(polygon, 1));
            SupportQueryDiagnostics.Reset();
            Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out var member));
            long hits = SharedMemberFactHits();
            Assert.True(hits > 0);
            Assert.Equal(BitConverter.DoubleToInt64Bits(cosine == 1 ? 1 : unadjusted.Y.Lower),
                BitConverter.DoubleToInt64Bits(member.UpwardLower));
            using (SupportReferenceEvaluation.Begin())
            {
                Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out var reference));
                Assert.Equal(reference, member);
            }
            Assert.Equal(hits, SharedMemberFactHits());
        }
    }

    [Fact]
    public void RepresentedSlopeAdjustedNormalIsNeverShared()
    {
        using var counters = new WorldFormCounters();
        var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var scene = new WorldFormScene(world, new(Vector2.Zero, 0, 0.2f, 0.4f, 0.4f, 0.7f));
        var box = new BoxShape(new(0.9f, 0.2f, 1.1f));
        Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.37f);
        StaticHandle owner = world.AddStatic(box, new(new(0, -0.1f, 0), yaw));
        Assert.Equal(SupportStatus.Walkable, scene.Find().Status);
        var source = JoltBoxPolygons(world, owner).Single(face => SupportFootprintPolygon.Orientation(face) == GeometrySign.Positive);
        var top = new InstalledSupportWorldFace(source, []);
        const float equalityCosine = 1, interiorCosine = 0.7f;
        GeometryVector unadjusted = GeometryVectorOperations.Normalize(top.Normal.Bounds);
        Assert.True(unadjusted.IsResolved);
        Assert.True(unadjusted.Y.Lower < equalityCosine,
            "The equality query must enter the slope-adjustment branch.");
        Assert.True(unadjusted.Y.Upper >= equalityCosine);
        Assert.True(unadjusted.Y.Lower > interiorCosine);
        AssertMemberFactInterval(unadjusted.Y, top.MemberFacts.NormalBounds.Y);
        _output.WriteLine($"Unadjusted upward [{unadjusted.Y.Lower:R}, {unadjusted.Y.Upper:R}], " +
            $"lower bits {BitConverter.DoubleToInt64Bits(unadjusted.Y.Lower):X16}.");

        var matrix = InstalledPoseOracle.JoltRepresented(JoltCurvedInstallationOracle.Normalize(yaw));
        var twice = new InstalledPoseOracle.R(2, 1);
        var edgeX = matrix.X * (InstalledPoseOracle.R.From(box.HalfExtents.X) * twice);
        var edgeZ = matrix.Z * (InstalledPoseOracle.R.From(box.HalfExtents.Z) * twice);
        var normal = InstalledPoseOracle.V.Cross(edgeZ, edgeX);
        Assert.Equal(InstalledPoseOracle.R.Zero, normal.X);
        Assert.Equal(InstalledPoseOracle.R.Zero, normal.Z);
        Assert.True(normal.Y > InstalledPoseOracle.R.Zero);
        Assert.Equal(normal.Y.Square(),
            InstalledPoseOracle.R.From(equalityCosine).Square() * normal.LengthSquared);

        var polygon = new SupportPolygon();
        polygon.BindRepresented(owner, top);
        Assert.True(polygon.HasSource);
        Assert.Same(top.MemberFacts, polygon.SharedMemberFacts);
        Assert.Equal(GeometrySign.Zero, polygon.SourcePredicates.NormalSlope(polygon, equalityCosine));
        var json = new JsonSerializerOptions { IncludeFields = true };
        foreach (float cosine in new[] { equalityCosine, interiorCosine, equalityCosine })
        {
            var request = FootSupport.DescribeFootprint(scene.Query) with { CosMaxSlope = cosine };
            SupportQueryDiagnostics.Reset();
            Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out var member));
            long hits = SharedMemberFactHits();
            Assert.True(hits > 0);
            Assert.Equal(BitConverter.DoubleToInt64Bits(cosine == equalityCosine ? equalityCosine : unadjusted.Y.Lower),
                BitConverter.DoubleToInt64Bits(member.UpwardLower));
            using (SupportReferenceEvaluation.Begin())
            {
                Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out var reference));
                Assert.Equal(reference, member);
                Assert.Equal(JsonSerializer.Serialize(reference, json), JsonSerializer.Serialize(member, json));
            }
            Assert.Equal(hits, SharedMemberFactHits());
        }
        AssertMemberFactInterval(unadjusted.Y, top.MemberFacts.NormalBounds.Y);
    }

    static void AssertMemberFactInterval(GeometryInterval expected, GeometryInterval actual)
    {
        Assert.Equal(expected.IsResolved, actual.IsResolved);
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Lower), BitConverter.DoubleToInt64Bits(actual.Lower));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Upper), BitConverter.DoubleToInt64Bits(actual.Upper));
    }

    static void AssertMemberFactNumber(FeatureNumber expected, FeatureNumber actual)
    {
        Assert.Equal(expected.IsResolved, actual.IsResolved);
        Assert.Equal(expected.IsExact, actual.IsExact);
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Value), BitConverter.DoubleToInt64Bits(actual.Value));
        AssertMemberFactInterval(expected.Bounds, actual.Bounds);
    }

    static void AssertMemberFactOutput(GeometryVectorOutput expected, GeometryVectorOutput actual)
    {
        Assert.Equal(expected.IsResolved, actual.IsResolved);
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Value.X), BitConverter.SingleToInt32Bits(actual.Value.X));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Value.Y), BitConverter.SingleToInt32Bits(actual.Value.Y));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Value.Z), BitConverter.SingleToInt32Bits(actual.Value.Z));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Error), BitConverter.SingleToInt32Bits(actual.Error));
    }

    static long SharedMemberFactHits() => SupportQueryDiagnostics.Snapshot().SharedMemberFacts;

    [Fact]
    public void SharedMemberFactsCountersSurviveThreadStateSubtractionAndMerge()
    {
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            SupportQueryDiagnostics.Record(SupportQueryCounter.SharedMemberFacts, 3);
            SupportQueryCounts first = SupportQueryDiagnostics.Snapshot();
            SupportQueryDiagnostics.Record(SupportQueryCounter.SharedMemberFacts, 2);
            SupportQueryCounts delta = SupportQueryDiagnostics.Snapshot() - first;
            SupportQueryDiagnostics.Reset();
            SupportQueryDiagnostics.Merge(delta, default);
            Assert.Equal(2, SharedMemberFactHits());
            SupportQueryDiagnostics.Merge(first, default);
            Assert.Equal(5, SharedMemberFactHits());
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
    }

    [Fact]
    public void WorldFormMatchesReferenceOnEveryCostScene()
    {
        SupportCostRow[] rows = CostRows();
        using var counters = new WorldFormCounters();
        using var other = new WorldFormScene(rows.Single(row => row.Name == "stairs hull"));
        long coldBuilds = 0;
        foreach (SupportCostRow row in rows)
        {
            using var scene = new WorldFormScene(row);
            scene.Checked($"{row.Name} cold", out long builds);
            coldBuilds += builds;
            scene.Checked($"{row.Name} warm", out builds);
            Assert.True(builds == 0, $"{row.Name} warm built {builds} world forms.");
            other.Checked($"{row.Name} interleaved other", out _);
            scene.Checked($"{row.Name} interleaved", out builds);
            Assert.Equal(0, builds);
            scene.CheckedFootprint($"{row.Name} raw members");
            SupportQueryDiagnostics.Reset();
            scene.Find();
            long shared = SharedMemberFactHits();
            _output.WriteLine($"SharedMemberFacts {row.Name}: {shared}");
            if (row.Name is "flat box" or "flat hull" or "flat mesh" or "stairs box" or "stairs hull" or "stairs mesh")
                Assert.True(shared > 0, $"{row.Name} did not read stored member facts.");
            SupportQueryDiagnostics.Reset();
            using (SupportReferenceEvaluation.Begin()) scene.Find();
            Assert.Equal(0, SharedMemberFactHits());
            if (row.Name == "stairs box")
            {
                SupportQueryDiagnostics.Reset();
                scene.Find();
                Assert.True(SupportQueryDiagnostics.Snapshot().StairStratum > 0);
            }
            if (row.Name.StartsWith("flat ", StringComparison.Ordinal) ||
                row.Name.StartsWith("stairs ", StringComparison.Ordinal))
                scene.CheckedSubstep($"{row.Name} substep");
        }
        Assert.True(coldBuilds > 0);
    }

    [Fact]
    public void WarmFindBuildsNoWorldForm()
    {
        using var counters = new WorldFormCounters();
        using var scene = new WorldFormScene(CostRows().Single(row => row.Name == "flat box"), useJolt: true);
        SupportSample cold = scene.Checked("cold", out long coldBuilds);
        SupportSample warm = scene.Checked("warm", out long warmBuilds);
        Assert.Equal(SupportStatus.Walkable, cold.Status);
        Assert.Equal(1, coldBuilds);
        Assert.Equal(0, warmBuilds);
        Assert.Equal(cold, warm);
    }

    [Fact]
    public void ChangedStaticPoseRebuildsWorldForm()
    {
        using var counters = new WorldFormCounters();
        using var scene = new WorldFormScene(CostRows().Single(row => row.Name == "flat box"), useJolt: true);
        SupportSample before = scene.Checked("before", out _);
        scene.Physics.Rebase(new(0, 0.125f, 0));
        SupportSample after = scene.Checked("after", out long builds);
        Assert.Equal(1, builds);
        Assert.Equal(SupportStatus.Walkable, after.Status);
        Assert.Equal(before.Height - 0.125f, after.Height);
        scene.Checked("after warm", out builds);
        Assert.Equal(0, builds);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void RebuiltWorldMatchesReference()
    {
        using var raised = new SupportFootprintScene();
        SupportFootprintSourceFixture.InstallPolyhedron(raised, new BoxShape(new(2, 1, 2)), Pose.At(new(0, -0.75f, 0)));
        foreach (string kind in new[] { "box", "hull", "mesh" })
        {
            using var first = SupportGateCostScenes.AuthoredFlat(kind, true);
            var cold = Read(first, 0);
            Read(raised, 0.25);
            var warm = Read(first, 0);
            using var rebuilt = SupportGateCostScenes.AuthoredFlat(kind, true);
            var replay = Read(rebuilt, 0);
            SupportFootprintEquivalence.AssertSame(cold.Sample, warm.Sample, kind);
            SupportFootprintEquivalence.AssertSame(cold.Sample, replay.Sample, kind);
            Assert.Equal(cold.Raw, warm.Raw);
            Assert.Equal(cold.Raw, replay.Raw);
        }

        static (SupportSample Sample, SupportFootprintMember[] Raw) Read(SupportFootprintScene scene, double authoredTop)
        {
            IPhysicsWorld world = scene.Physics;
            using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
            var query = new FootSupportQuery(Vector2.Zero, 0, 0.2f, 0.4f, 0.4f, MathF.Cos(MathF.PI / 4));
            var request = FootSupport.DescribeFootprint(query);
            var capability = Capability(world);
            var members = new SupportFootprintMember[256];
            var raw = capability.QuerySupportFootprint(lease, request, members, new ulong[1024]);
            Assert.Equal(CapsuleFeatureStatus.Complete, raw.Status);
            var support = SupportFootprintEquivalence.AssertMatchesReference(() => FootSupport.Find(null, world, lease, query));
            Assert.Equal(SupportStatus.Walkable, support.Status);
            Assert.Equal(authoredTop, support.Height);
            var expected = Members(scene, request).Where(member => member.HasDiscMaximum).ToArray();
            Assert.NotEmpty(expected);
            var attained = members.Take(raw.Members).Where(member => member.HasDiscMaximum).ToArray();
            Assert.Equal(expected.Select(member => (member.Static, member.ElementId)), attained.Select(member => (member.Static, member.ElementId)));
            Assert.All(attained, member => Assert.Equal(authoredTop, member.DiscHeightUpper));
            SupportFootprintEquivalence.AssertMatchesReference(capability, lease, request);
            return (support, members[..raw.Members]);
        }
    }

    [Theory]
    [InlineData("flat box")]
    [InlineData("flat hull")]
    [InlineData("stairs box")]
    public void WarmFindWithWorldFormAllocatesNothing(string name)
    {
        using var scene = new WorldFormScene(CostRows().Single(row => row.Name == name), useJolt: true);
        using IPhysicsQueryLease lease = scene.AcquireLease();
        SupportSample cold = default;
        Assert.True(CountRepresentedCaptures(() => cold = scene.Find(lease)) > 0);
        Assert.Equal(0, CountRepresentedCaptures(() => SupportFootprintEquivalence.AssertSame(cold, scene.Find(lease))));
        SupportSample warm = default;
        long bytes = 0;
        int captures = CountRepresentedCaptures(() =>
            bytes = AllocationMeasurement.Measure($"{nameof(WarmFindWithWorldFormAllocatesNothing)} {name}", () =>
                warm = scene.Find(lease)));
        Assert.Equal(0, bytes);
        Assert.Equal(0, captures);
        SupportFootprintEquivalence.AssertSame(cold, warm);
    }

    static int CountRepresentedCaptures(Action find)
    {
        int captures = 0;
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (entering && phase == ContactAllocationPhase.RepresentedSupportCapture && !SupportReferenceEvaluation.Active)
                captures++;
        });
        try { find(); }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }
        return captures;
    }

    static SupportCostRow[] CostRows() => [.. SupportGateCostScenes.Rows().Select(row => (SupportCostRow)row[0])];

    // A box, a hull and a compound of two boxes, each under the query's footprint.
    static IPhysicsWorld MixedWorld()
    {
        var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0)));
        world.AddStatic(new ConvexHullShape(
        [
            new(-0.3f, -0.1f, -0.3f), new(0.3f, -0.1f, -0.3f), new(-0.3f, -0.1f, 0.3f), new(0.3f, -0.1f, 0.3f),
            new(-0.3f, 0.02f, -0.3f), new(0.3f, 0.02f, -0.3f), new(-0.3f, 0.02f, 0.3f), new(0.3f, 0.02f, 0.3f),
        ]), Pose.At(new(0.2f, 0, 0.1f)));
        world.AddStatic(new CompoundShape(
        [
            new CompoundChild(new BoxShape(new(0.1f, 0.03f, 0.1f)), Pose.At(new(-0.1f, 0, 0))),
            new CompoundChild(new BoxShape(new(0.1f, 0.03f, 0.1f)),
                new Pose(new(0.1f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f))),
        ]), Pose.At(new(0.1f, 0.01f, 0.2f)));
        return world;
    }

    /// <summary>Enables this thread's support counters for its lifetime.</summary>
    sealed class WorldFormCounters : IDisposable
    {
        internal WorldFormCounters()
        {
            SupportQueryDiagnostics.Enable(true);
            SupportQueryDiagnostics.Reset();
        }

        public void Dispose() => SupportQueryDiagnostics.Enable(false);
    }

    /// <summary>One world and one Find request, with world form lookups and live pose writers that bypass the
    /// static geometry version.</summary>
    sealed class WorldFormScene : IDisposable
    {
        readonly SupportFootprintScene? _scene;
        readonly IPhysicsWorldQueryView? _view;
        readonly SupportCostRow? _row;
        readonly Func<float, float, float>? _height;
        readonly Func<float, float, Vector3>? _normal;

        internal IPhysicsWorld Physics { get; }
        internal BepuPhysicsWorld World => (BepuPhysicsWorld)Physics;
        internal SupportFootprintScene Installed => _scene!;
        internal FootSupportQuery Query { get; }

        internal WorldFormScene(SupportCostRow row, bool useJolt = false)
        {
            _row = row;
            if (row.Analytic)
            {
                _height = (x, _) => row.HeightAt(x);
                _normal = (x, _) => row.NormalAt(x);
            }
            _scene = SupportGateCostScenes.Build(row, candidate: useJolt);
            Physics = _scene.Physics;
            _view = Physics.CreateQueryViewExcludingStatics([]);
            Query = row.Query;
        }

        internal WorldFormScene(IPhysicsWorld world, FootSupportQuery query)
        {
            Physics = world;
            Query = query;
        }

        internal IPhysicsWorld Target => _view ?? Physics;

        internal IPhysicsQueryLease AcquireLease() => ((IPhysicsQueryLeaseSource)Target).AcquireQueryReadLease();

        internal SupportSample Find()
        {
            using IPhysicsQueryLease lease = AcquireLease();
            return Find(lease);
        }

        internal SupportSample Find(IPhysicsQueryLease lease) =>
            FootSupport.Find(_height, _normal, Target, lease, Query);

        /// <summary>One Find checked against the reference, with the world forms the optimized run built. The
        /// reference run builds none.</summary>
        internal SupportSample Checked(string context, out long builds)
        {
            if (Physics is JoltPhysicsWorld)
            {
                SupportSample joltSample = default;
                builds = CountRepresentedCaptures(() =>
                    joltSample = SupportFootprintEquivalence.AssertMatchesReference(Find, context));
                return joltSample;
            }

            long optimized = -1;
            SupportSample sample = SupportFootprintEquivalence.AssertMatchesReference(() =>
            {
                SupportQueryDiagnostics.Reset();
                SupportSample found = Find();
                long built = SupportQueryDiagnostics.Snapshot().WorldFormBuilds;
                if (SupportReferenceEvaluation.Active) Assert.True(built == 0, $"{context}: the reference built {built}.");
                else optimized = built;
                return found;
            }, context);
            builds = optimized;
            return sample;
        }

        /// <summary>The raw complete footprint of this Find's request, checked member by member.</summary>
        internal void CheckedFootprint(string context)
        {
            using IPhysicsQueryLease lease = AcquireLease();
            SupportFootprintEquivalence.AssertMatchesReference((IPhysicsSupportFootprint)Target, lease,
                FootSupport.DescribeFootprint(Query), context);
        }

        /// <summary>One ground substep from the cost row's feet along its direction, checked with every support read.</summary>
        internal void CheckedSubstep(string context)
        {
            SupportCostRow row = _row!;
            MoveTuning tuning = SupportGateCostScenes.Tuning;
            using IPhysicsQueryLease lease = AcquireLease();
            SupportFootprintEquivalence.AssertMatchesReference(() => GroundCore.Step(row.Feet,
                row.Direction * tuning.WalkSpeed * row.Dt, row.Dt, tuning, new(),
                DryQueries.For(_height, _normal, Target, lease, tuning)), context);
        }

        internal StaticHandle[] Owners() => [.. HandlesOf(World).Keys.Order().Select(id => new StaticHandle(id))];

        /// <summary>The owner's published world form, read through the installed geometry cache's own lookup.</summary>
        internal InstalledSupportWorldForm? Form(StaticHandle owner)
        {
            var cache = World.InstalledSupportGeometryForTests;
            long version = World.StaticGeometryGeneration;
            Assert.Equal(CapsuleFeatureStatus.Complete, cache.GetOrCapture(SimulationOf(World), owner,
                HandlesOf(World)[owner.Value].Shape, version, out InstalledSupportGeometry? geometry));
            return geometry!.WorldForm;
        }

        internal SupportPolygon[] JoltInstalledPolygons()
        {
            var world = (JoltPhysicsWorld)Physics;
            using var lease = world.AcquireQueryReadLease();
            var sources = new List<SupportPolygon>();
            foreach (var owner in world.InstalledStatics.Keys.Order())
            {
                var handle = new StaticHandle(owner);
                var leaves = world.CopyLiveLeafBounds().Where(leaf => leaf.logical_id == (ulong)owner);
                var placements = leaves.ToDictionary(leaf => (int)leaf.leaf_id, leaf =>
                    new Pose(new(leaf.pose.position.x, leaf.pose.position.y, leaf.pose.position.z),
                        new(leaf.pose.orientation.x, leaf.pose.orientation.y, leaf.pose.orientation.z, leaf.pose.orientation.w)));
                foreach (var face in JoltFootprintOracle.CaptureUnderRead(world, handle))
                {
                    var pose = placements[face.Face.ElementId / SupportPolygons.FaceStride];
                    var coefficients = InstalledPoseOracle.JoltRepresented(pose.Orientation);
                    var basis = new RepresentedBasis(coefficients.X.AsSingle(), coefficients.Y.AsSingle(), coefficients.Z.AsSingle());
                    Assert.True(InstalledPoseOperator.TryCreateRepresented(pose, basis, out var map));
                    var vertices = face.Face.ExactVertices!;
                    var local = new Vector3[vertices.Length];
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        var point = coefficients.Inverse(vertices[i] - InstalledPoseOracle.V.From(pose.Position));
                        local[i] = point.AsSingle();
                        Assert.Equal(point, InstalledPoseOracle.V.From(local[i]));
                    }

                    var polygon = new SupportPolygon();
                    polygon.Begin(handle, face.Face.ElementId, local.Length);
                    polygon.BeginSource(map);
                    for (int i = 0; i < local.Length; i++)
                    {
                        polygon.SetSource(i, local[i]);
                        polygon.Set(i, map.Point(local[i], true), map.Edge(local[i], local[(i + 1) % local.Length], true));
                    }
                    polygon.Finish(FeaturePoint.Cross(polygon.Edges[0], polygon.Edges[1], true));
                    sources.Add(polygon);
                }
            }
            return sources.ToArray();
        }

        public void Dispose()
        {
            _view?.Dispose();
            if (_scene is not null) _scene.Dispose();
            else Physics.Dispose();
        }
    }
}
