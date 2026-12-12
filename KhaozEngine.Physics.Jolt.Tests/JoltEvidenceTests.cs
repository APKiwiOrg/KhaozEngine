using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltEvidenceTests
{
    private static readonly BoxShape Box = new(new Vector3(0.5f));
    private static readonly CapsuleShape Probe = new(0.25f, 0.5f);
    private static readonly Vector3 RayOrigin = new(0, 2, 0);

    [Theory, Trait("Category", "Native")]
    [Trait("Issue", "2106")]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEvidenceRayUsesRetainedAuthoredTriangleId(bool selectedView)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        const float leg = 17f / 16384;
        Vector3 x = new(leg, 0, 0), z = new(0, 0, leg);
        var mesh = new TriangleMeshShape([Vector3.Zero, x, z, x, z, Vector3.Zero], [0, 0, 1, 0, 1, 2, 3, 4, 5]);
        StaticHandle ground = world.AddStatic(mesh, Pose.Identity);
        var origin = new Vector3(leg / 4, 1, leg / 4);
        if (selectedView)
        {
            StaticHandle blocker = world.AddStatic(Box, Pose.At(new(0, 0.75f, 0)));
            using var view = world.CreateQueryViewExcludingStatics([blocker]);
            AssertEvidence((IPhysicsQueryLeaseSource)view);
        }
        else AssertEvidence(world);

        void AssertEvidence(IPhysicsQueryLeaseSource source)
        {
            using var lease = source.AcquireQueryReadLease();
            var capture = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(source);
            var ray = Assert.IsAssignableFrom<IPhysicsStaticEvidenceRaycast>(source);
            var faces = new System.Collections.Generic.List<PhysicsEvidenceFace>();
            Assert.Equal(PhysicsEvidenceStatus.Complete, capture.CaptureStaticEvidence(lease, new(-1), new(1), 8,
                (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> _) =>
                {
                    faces.Add(face);
                    return true;
                }));
            PhysicsEvidenceFace captured = Assert.Single(faces);
            Assert.Equal(ground, captured.Static);
            Assert.Equal(1, captured.Feature);

            Assert.Equal(PhysicsEvidenceStatus.Complete, ray.RaycastStaticEvidence(lease, origin, -Vector3.UnitY, 2,
                out RayHit? evidence, out int leaf, out int feature));
            Assert.Equal(ground, Assert.IsType<RayHit>(evidence).Body);
            Assert.Equal(captured.Leaf, leaf);
            Assert.Equal(captured.Feature, feature);
        }
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(0.5f, -2f, 4f, 1.25)]
    [InlineData(0.03125f, -2f, 4f, 1.71875)]
    [InlineData(0.5f, -0.75f, -1f, 0)]
    public void CertifiedWitnessContainsExactFirstEvent(float halfWidth, float start, float delta, double exactEvent)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var sweep = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(world);
        var capsule = new CapsuleQueryDimensions(Probe.Radius, Probe.Length);
        var pose = Pose.At(new(start, 0, 0));
        Vector3 displacement = new(delta, 0, 0);
        var clear = sweep.SweepCapsuleCertified(capsule, pose, displacement);
        Assert.Equal(new CapsuleSweepResult(CapsuleSweepStatus.Clear, MathF.Abs(delta), null, 0), clear);

        world.AddStatic(new BoxShape(new(halfWidth, 0.5f, 0.5f)), Pose.Identity);
        var hit = sweep.SweepCapsuleCertified(capsule, pose, displacement);
        Assert.Equal(CapsuleSweepStatus.Hit, hit.Status);
        Assert.True(hit.ClearThroughDistance <= exactEvent && exactEvent <= hit.ImpactDistance);
        Assert.InRange(hit.CertifiedErrorMetres, 0, 0.001f);
        if (exactEvent == 0) Assert.Equal(0, hit.ClearThroughDistance);
        Assert.Equal(default, sweep.SweepCapsuleCertified(capsule, pose, new(float.NaN, 0, 0)));
    }

    [Fact, Trait("Category", "Native")]
    public void StreamedStaticPublishesExactlyOneSelectionChange()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle old = world.AddStatic(Box, Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics([old]);
        var ray = Assert.IsAssignableFrom<IPhysicsStaticEvidenceRaycast>(view);
        var source = Assert.IsAssignableFrom<IPhysicsStaticGeometrySource>(view);
        long generation = source.StaticGeometryGeneration;
        using (var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease())
        {
            Assert.False(view.Raycast(RayOrigin, -Vector3.UnitY, 4, out _));
            Assert.Equal(PhysicsEvidenceStatus.Complete, ray.RaycastStaticEvidence(lease, RayOrigin, -Vector3.UnitY, 4,
                out RayHit? miss, out int leaf));
            Assert.Null(miss);
            Assert.Equal(-1, leaf);
        }

        StaticHandle replacement;
        using (var mutation = world.AcquireStaticMutationLease())
        {
            world.RemoveStatic(old);
            replacement = world.AddStatic(new CompoundShape([new(Box, Pose.At(new(8, 0, 0))), new(Box, Pose.Identity)]),
                Pose.Identity);
            Assert.Equal(generation + 2, mutation.StaticGeometryGeneration);
        }
        Assert.NotEqual(old, replacement);
        AssertReplacement();
        world.Step(1f / 60f);
        AssertReplacement();

        void AssertReplacement()
        {
            using var read = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
            Assert.Equal(generation + 2, source.StaticGeometryGeneration);
            Assert.True(view.Raycast(RayOrigin, -Vector3.UnitY, 4, out RayHit ordinary));
            Assert.Equal(replacement, ordinary.Body);
            Assert.Equal(PhysicsEvidenceStatus.Complete, ray.RaycastStaticEvidence(read, RayOrigin, -Vector3.UnitY, 4,
                out RayHit? evidence, out int hitLeaf));
            Assert.Equal(ordinary, evidence);
            Assert.Equal(1, hitLeaf);
        }
    }

    [Fact, Trait("Category", "Native")]
    public void UnresolvedOrShortEvidenceLeavesBufferUntouched()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var contacts = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(world);
        StaticHandle wall = world.AddStatic(Box, Pose.At(new(-0.625f, 0, 0)));
        StaticHandle floor = world.AddStatic(Box, Pose.At(new(0, -1.0078125f, 0)));
        var sentinel = new CapsuleContact(Vector3.UnitZ, 7, false, 99, 1, 2);
        CapsuleContact[] destination = [sentinel, sentinel];
        var shortResult = contacts.QueryCapsuleContacts(Probe, Pose.Identity, 0.01f, destination.AsSpan(0, 1));
        Assert.False(shortResult.Complete);
        Assert.Equal(0, shortResult.Written);
        Assert.Equal(2, shortResult.RequiredCapacity);
        Assert.Equal(new[] { sentinel, sentinel }, destination);

        var refusedLayer = Assert.Throws<PhysicsContactCapabilityException>(() => contacts.QueryCapsuleContacts(Probe,
            Pose.Identity, 0.01f, destination, new QueryFilter(QueryMobility.All, 1)));
        Assert.Equal(PhysicsContactCapabilityFailure.UnsupportedLayers, refusedLayer.Reason);
        Assert.Equal(1u, refusedLayer.Layers);
        // A finite pose beyond the represented arithmetic domain cannot authenticate contact samples.
        var bad = contacts.QueryCapsuleContacts(Probe, Pose.At(new(float.MaxValue, 0, 0)), 0.01f, destination);
        Assert.False(bad.Complete);
        Assert.Equal(0, bad.Written);
        Assert.Equal(0, bad.RequiredCapacity);
        Assert.Equal(new[] { sentinel, sentinel }, destination);

        var complete = contacts.QueryCapsuleContacts(Probe, Pose.Identity, 0.01f, destination);
        Assert.True(complete.Complete);
        Assert.Equal(2, complete.Written);
        Assert.Equal(2, complete.RequiredCapacity);
        Assert.Contains(destination, c => c.BodyHandle == wall.Value && c.Separation < 0 && c.Normal == Vector3.UnitX);
        Assert.Contains(destination, c => c.BodyHandle == floor.Value && c.Separation > 0 && c.Normal == Vector3.UnitY);

        AssertUnprovedConvexSideRefusesContactReceipt(destination, sentinel);
    }

    private static void AssertUnprovedConvexSideRefusesContactReceipt(CapsuleContact[] destination, CapsuleContact sentinel)
    {
        var boxPose = new Pose(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan(0.5f)));
        var basis = JoltRepresentedBasis.From(boxPose.Orientation);
        Assert.True(InstalledPoseOperator.TryCreateRepresented(boxPose, basis, out var exact));
        var lessCertain = exact.Z with
        {
            Z = FeatureNumber.Enclosed(GeometryInterval.Enclose(Math.BitDecrement(exact.Z.Z.Value),
                Math.BitIncrement(exact.Z.Z.Value))),
        };
        var enclosed = InstalledPoseOperator.CreateForTests(exact.X, exact.Y, lessCertain, boxPose.Position,
            exact.RepresentedX, exact.RepresentedY, exact.RepresentedZ);
        Assert.True(enclosed.IsResolved);

        var leaf = new InstalledColliderLeaf(1, 0, 0, boxPose, Box, default, new(-1), new(1), 0, true);
        var workspace = new JoltContactWorkspace();
        var complete = Query(exact);
        Assert.True(complete.Complete);
        Assert.Contains(destination[..complete.Written], contact => contact.BodyHandle == leaf.LogicalBodyId);

        Array.Fill(destination, sentinel);
        var refused = Query(enclosed);
        Assert.False(refused.Complete);
        Assert.Equal(0, refused.Written);
        Assert.Equal(0, refused.RequiredCapacity);
        Assert.Equal(new[] { sentinel, sentinel }, destination);

        CapsuleContactResult Query(InstalledPoseOperator map)
        {
            Assert.True(PhysicsEvidenceSnapshot.TryCreate(1, [leaf with { ExactMap = map }], [leaf.Key], out var snapshot));
            return JoltContactEvidence.Query(new(snapshot, new PhysicsSelection(1)),
                new CapsuleQueryDimensions(0.25f, 0), Pose.At(new(-0.25f, 0.625f, 0.125f)), 0.075f, destination,
                workspace);
        }
    }

    [Fact, Trait("Category", "Native")]
    public void ContactFeaturesStayOnTheRequestedSubnormalAxis()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var queries = (IPhysicsCapsuleGeometryQueries)world;
        world.AddStatic(new BoxShape(new(0.5f, 0.5f, 0.6f)), Pose.At(new(0, -0.5f, 0)));
        var destination = new CapsuleContact[8];
        var face = queries.QueryCapsuleContacts(new CapsuleQueryDimensions(0.25f, 0),
            Pose.At(new(0.75f, -0.25f, 0.125f)), 0.01f, destination);
        Assert.True(face.Complete);
        var interior = Assert.Single(destination[..face.Written]);

        // The entire 3e axis ends below the box top. Only the same side face can support its contacts.
        var sentinel = new CapsuleContact(Vector3.UnitZ, 7, false, 99, 1, 2);
        Array.Fill(destination, sentinel);
        var result = queries.QueryCapsuleContacts(new CapsuleQueryDimensions(0.25f, 3 * float.Epsilon),
            Pose.At(new(0.75f, -2 * float.Epsilon, 0.125f)), 0.01f, destination);
        if (!result.Complete)
        {
            Assert.Equal(0, result.Written);
            Assert.Equal(0, result.RequiredCapacity);
            Assert.All(destination, contact => Assert.Equal(sentinel, contact));
            return;
        }

        var contacts = destination[..result.Written];
        Assert.NotEmpty(contacts);
        Assert.All(contacts, contact => Assert.Equal(interior.FeatureId, contact.FeatureId));
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false, 0.375f, -0.375f)]
    [InlineData(true, 0.6875f, -0.0625f)]
    public void AnalyticContactRetainsTheSignedDepthOfTheClosestBoundary(bool cylinder, float x, float separation)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        PhysicsShape shape = cylinder ? new CylinderShape(0.5f, 1) : Box;
        var pose = Pose.At(new(0, cylinder ? -0.5f : 0, 0));
        StaticHandle body = world.AddStatic(shape, pose);
        var contacts = new CapsuleContact[2];
        var result = world.QueryCapsuleContacts(Probe, Pose.At(new(x, 0, 0)), 0.01f, contacts);
        Assert.True(result.Complete);
        Assert.Equal(1, result.Written);
        Assert.Equal(body.Value, contacts[0].BodyHandle);
        Assert.Equal(Vector3.UnitX, contacts[0].Normal);
        Assert.InRange(MathF.Abs(contacts[0].Separation - separation), 0, result.CertifiedErrorMetres);
    }

    [Fact, Trait("Category", "Native")]
    public void ContactOnAnUncachedBoxIncludesTheClosestEdgeInterior()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = world.AddStatic(Box, Pose.Identity);
        var contacts = new CapsuleContact[2];
        var pose = Pose.At(new(0.625f, 0, 0.625f));
        var result = world.QueryCapsuleContacts(Probe, pose, 0.01f, contacts);

        Assert.True(result.Complete);
        var contact = Assert.Single(contacts[..result.Written], row => row.BodyHandle == box.Value);
        var offset = new Vector3(0.125f, 0, 0.125f);
        double separation = Math.Sqrt(2) * 0.125 - Probe.Radius;
        Assert.InRange(Math.Abs(contact.Separation - separation), 0, result.CertifiedErrorMetres);
        Assert.InRange(Vector3.Distance(Vector3.Normalize(offset), contact.Normal), 0, 0.000001f);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData("missing")]
    [InlineData("inward")]
    [InlineData("stale")]
    public unsafe void IncompleteNativeLeafCoverageCannotPublishAPrefix(string fault)
    {
        bool inject = false;
        khaoz_leaf_bounds[] currentRows = [];
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default, Intercept);
        world.AddStatic(new CompoundShape([new(Box, Pose.Identity), new(Box, Pose.At(new(4, 0, 0)))]), Pose.Identity);
        var remote = world.AddStatic(Box, Pose.At(new(8, 0, 0)));
        var displacement = new Vector3(4, 0, 0);
        var start = Pose.At(new(-2, 0, 0));
        Assert.Equal(CapsuleSweepStatus.Hit, world.SweepCapsuleCertified(Probe, start, displacement).Status);

        world.RemoveStatic(remote);
        currentRows = world.CopyLiveLeafBounds();
        Assert.Equal(2, currentRows.Length);
        inject = true;
        Assert.Equal(default, world.SweepCapsuleCertified(Probe, start, displacement));

        int Intercept(bool shape, uint kind, void* payload, int status, ref khaoz_counts counts)
        {
            if (!inject || shape || kind != (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE)
                return status;
            if (fault == "missing")
            {
                if (payload is null)
                {
                    counts.required--;
                    return status;
                }
                ((khaoz_leaf_evidence*)payload)[0].bounds = currentRows[0];
                counts.required = counts.written = 1;
                return 0;
            }
            if (payload is not null && status == 0)
            {
                ref var first = ref ((khaoz_leaf_evidence*)payload)[0].bounds;
                if (fault == "inward") first.minimum.x = 0;
                else if (fault == "stale") first.generation--;
            }
            return status;
        }
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void SweepDomainChecksOnlySelectedLeaves(bool moving)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(Box, Pose.Identity);
        var far = Pose.At(new(CapsuleGeneralSweepPolicy.MaximumStoredCoordinate + 1, 0, 0));
        StaticHandle excluded = default;
        if (moving)
            world.AddDynamic(Box, far, DynamicBodyDescription.WithMass(1));
        else
            excluded = world.AddStatic(Box, far);

        var start = Pose.At(new(0, 2, 0));
        var displacement = new Vector3(0, -2, 0);
        Assert.Equal(CapsuleSweepStatus.Unresolved, world.SweepCapsuleCertified(Probe, start, displacement).Status);

        using var view = world.CreateQueryViewExcludingStatics(moving ? [] : [excluded]);
        var result = ((IPhysicsCapsuleSweep)view).SweepCapsuleCertified(Probe, start, displacement,
            moving ? QueryFilter.StaticsOnly : default);
        Assert.Equal(CapsuleSweepStatus.Hit, result.Status);
        Assert.InRange(1, result.ClearThroughDistance, result.ImpactDistance!.Value);
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2128")]
    public void WarmSweepEligibilityWorkIsIndependentOfUnrelatedInstalledStatics()
    {
        const int unrelatedCount = 128;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { BodyCapacity = unrelatedCount + 2 });
        var sphere = new SphereShape(0.5f);
        world.AddStatic(Box, Pose.Identity);
        world.AddStatic(sphere, Pose.At(new Vector3(16, 0, 0)));
        var start = Pose.At(RayOrigin);
        var displacement = new Vector3(0, -2, 0);
        var dimensions = new CapsuleQueryDimensions(Probe.Radius, Probe.Length);

        var sparse = ReadWarm(out var sparseWork);
        Assert.Equal(CapsuleSweepStatus.Hit, sparse.Status);
        for (int i = 0; i < unrelatedCount; ++i)
            world.AddStatic(i % 2 == 0 ? Box : sphere, Pose.At(new Vector3(32 + i * 2, 0, 0)));

        var dense = ReadWarm(out var denseWork);
        Assert.Equal(sparse, dense);
        Assert.Equal(sparseWork.AdmissionVisits, denseWork.AdmissionVisits);

        CapsuleSweepResult ReadWarm(out CapsuleSweepWork work)
        {
            world.SweepCapsuleCertified(Probe, start, displacement);
            return world.SweepWithBudgetForTests(null, dimensions, start, displacement, QueryFilter.StaticsOnly,
                CapsuleGeneralSweepPolicy.MaximumDescendants, out work);
        }
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2128")]
    public void RepublishedSweepsUseTheNewInventoryWhenBothSnapshotBuffersAreReused()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(Box, Pose.Identity);
        var start = Pose.At(RayOrigin);
        var displacement = new Vector3(0, -2, 0);
        CapsuleSweepResult Sweep() => world.SweepCapsuleCertified(Probe, start, displacement);
        var expected = Sweep();
        Assert.Equal(CapsuleSweepStatus.Hit, expected.Status);

        var far = Pose.At(new Vector3(CapsuleGeneralSweepPolicy.MaximumStoredCoordinate + 1, 0, 0));
        StaticHandle outside = world.AddStatic(Box, far);
        Assert.Equal(CapsuleSweepStatus.Unresolved, Sweep().Status);

        world.RemoveStatic(outside);
        Assert.Equal(expected, Sweep());
        world.AddStatic(Box, Pose.At(new Vector3(16, 0, 0)));
        Assert.Equal(expected, Sweep());
    }

    [Fact, Trait("Category", "Native")]
    public void InstalledIndexMatchesExhaustiveClosedBoxSelection()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle excluded = world.AddStatic(Box, Pose.At(new(0, 0, -0.5f)));
        var bodies = new (StaticHandle Handle, Vector3 Center)[4];
        for (int i = 0; i < bodies.Length; i++)
        {
            Vector3 center = new(i - 1.5f, 0, i % 2);
            bodies[i] = (world.AddStatic(Box, Pose.At(center)), center);
        }
        using var view = (JoltQueryView)world.CreateQueryViewExcludingStatics([excluded]);
        using var lease = view.AcquireQueryReadLease();
        var aperture = new PhysicsAabb(new(-0.75f, -0.25f, -0.5f), new(0.75f, 0.25f, 0.5f));
        var expected = new System.Collections.Generic.List<int>();
        foreach (var (handle, center) in bodies)
        {
            Vector3 lo = center - Box.HalfExtents, hi = center + Box.HalfExtents;
            if (hi.X >= aperture.Lower.X && lo.X <= aperture.Upper.X &&
                hi.Y >= aperture.Lower.Y && lo.Y <= aperture.Upper.Y &&
                hi.Z >= aperture.Lower.Z && lo.Z <= aperture.Upper.Z)
                expected.Add(handle.Value);
        }
        Span<int> candidates = stackalloc int[bodies.Length + 1];
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.CollectLiveCandidatesForTests(lease, aperture,
            QueryFilter.StaticsOnly, candidates, out int count, view));
        Assert.Equal(expected, candidates[..count].ToArray());
    }

    [Fact, Trait("Category", "Native")]
    public void SurfaceEvidenceUsesItsSelectedReceiverAndOriginalLease()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var foreign = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle omitted = world.AddStatic(Box, Pose.At(new(0, -0.75f, 0)));
        StaticHandle deck = world.AddStatic(Box, Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics([omitted]);
        using var other = world.CreateQueryViewExcludingStatics([]);
        var features = Assert.IsAssignableFrom<IPhysicsCapsuleFeatures>(view);
        var supports = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(view);
        var capture = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(view);
        var pose = Pose.At(Vector3.UnitY);
        var proposal = new SupportFootprintProposal(Probe, Pose.At(new(0, 1.125f, 0)), 0.25f);
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, 0.499, 0.501, 0.8f, 0.0001f, proposal, proposal);
        var faces = new CapsuleIncidentFace[4];
        var members = new SupportFootprintMember[8];
        var joins = new ulong[8];

        using (var invalid = foreign.AcquireQueryReadLease())
            Assert.Throws<ArgumentException>(() => features.QueryCapsuleFeature(invalid, deck, Probe, pose, 0.001f, faces));
        using (var sibling = ((IPhysicsQueryLeaseSource)other).AcquireQueryReadLease())
            Assert.Throws<ArgumentException>(() => features.QueryCapsuleFeature(sibling, deck, Probe, pose, 0.001f, faces));

        CapsuleFeatureResult feature;
        SupportFootprintResult footprint;
        using (var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease())
        {
            Assert.Equal(CapsuleFeatureStatus.Unavailable,
                features.QueryCapsuleFeature(lease, omitted, Probe, pose, 0.001f, faces).Status);
            feature = features.QueryCapsuleFeature(lease, deck, Probe, pose, 0.001f, faces);
            Assert.Equal(CapsuleFeatureStatus.Complete, feature.Status);
            features.AssertFeatureCurrent(feature, lease);
            Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongReceiver,
                Assert.Throws<PhysicsEvidenceCurrentnessException>(
                    () => ((IPhysicsCapsuleFeatures)other).AssertFeatureCurrent(feature, lease)).Reason);

            footprint = supports.QuerySupportFootprint(lease, request, members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, footprint.Status);
            supports.AssertFootprintCurrent(footprint, lease);
            Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongReceiver,
                Assert.Throws<PhysicsEvidenceCurrentnessException>(
                    () => ((IPhysicsSupportFootprint)other).AssertFootprintCurrent(footprint, lease)).Reason);
            foreach (var (source, origin, generation, reason) in new[]
            {
                (foreign, lease.Origin, lease.GeometryGeneration, PhysicsEvidenceCurrentnessFailure.WrongSource),
                (world, Vector3.UnitX, lease.GeometryGeneration, PhysicsEvidenceCurrentnessFailure.WrongOrigin),
                (world, lease.Origin, lease.GeometryGeneration + 1, PhysicsEvidenceCurrentnessFailure.WrongGeneration),
            })
            {
                var forged = footprint.WithCapturedMetadataForTests(source, origin, generation);
                var refusal = Assert.Throws<PhysicsEvidenceCurrentnessException>(
                    () => supports.AssertFootprintCurrent(forged, lease));
                Assert.Equal(reason, refusal.Reason);
                Assert.Equal(origin, refusal.ResultOrigin);
                Assert.Equal(generation, refusal.ResultGeneration);
            }

            var captured = new System.Collections.Generic.HashSet<int>();
            Assert.Equal(PhysicsEvidenceStatus.Complete, capture.CaptureStaticEvidence(lease, new(-1), new(1), 6,
                (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices) =>
                {
                    Assert.Equal(deck, face.Static);
                    Assert.Equal(PhysicsEvidenceKind.SolidPolygon, face.Kind);
                    Assert.Equal(4, vertices.Length);
                    return captured.Add(face.Feature);
                }));
            Assert.Equal(6, captured.Count);
        }

        using var current = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        Assert.Equal(feature.GeometryGeneration, current.GeometryGeneration);
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongLease,
            Assert.Throws<PhysicsEvidenceCurrentnessException>(() => features.AssertFeatureCurrent(feature, current)).Reason);
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongLease,
            Assert.Throws<PhysicsEvidenceCurrentnessException>(() => supports.AssertFootprintCurrent(footprint, current)).Reason);
    }

    [Fact, Trait("Category", "Native")]
    public void NeighborhoodRefusesThe257thRelevantElementAtomically()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var neighborhood = Assert.IsAssignableFrom<IPhysicsSupportNeighborhood>(world);
        var deck = new BoxShape(new(1, 0.25f, 1));
        for (int i = 0; i < 257; i++)
            world.AddStatic(deck, Pose.At(new(0, -0.75f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var sentinel = new SupportElement { ElementId = 42 };
        var elements = new SupportElement[256];
        Array.Fill(elements, sentinel);
        var joins = new ulong[256 * SupportNeighborhoodResult.JoinWordsFor(256)];
        Array.Fill(joins, ulong.MaxValue);
        var result = neighborhood.QuerySupportNeighborhood(lease, Probe, Pose.Identity, 0.001f, elements, joins);
        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, result.Status);
        Assert.Equal(257, result.RequiredElements);
        Assert.Equal(0, result.Elements);
        Assert.All(elements, element => Assert.Equal(sentinel, element));
        Assert.All(joins, join => Assert.Equal(ulong.MaxValue, join));
    }
}
