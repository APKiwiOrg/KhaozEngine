using System;
using System.Numerics;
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

    [NativeTheory]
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

    [NativeFact]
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

    [NativeFact]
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
    }

    [NativeTheory]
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

    [NativeTheory]
    [InlineData("missing")]
    [InlineData("inward")]
    [InlineData("stale")]
    public void IncompleteNativeLeafCoverageCannotPublishAPrefix(string fault)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new CompoundShape([new(Box, Pose.Identity), new(Box, Pose.At(new(4, 0, 0)))]),
            Pose.Identity);
        using var lease = world.AcquireQueryReadLease();
        var publisher = new JoltEvidencePublisher(world);
        var records = world.CopyLiveLeafBounds();
        Assert.True(publisher.TryStageRows(records, lease.GeometryGeneration, out var complete));
        var displacement = new Vector3(4, 0, 0);
        var capsule = new CapsuleQueryDimensions(Probe.Radius, Probe.Length);
        var start = Pose.At(new(-2, 0, 0));
        var selection = new PhysicsSelection(lease.GeometryGeneration, SourceWorld: world, Receiver: world);
        var candidates = new int[records.Length];
        Assert.Equal(CapsuleSweepStatus.Hit,
            PhysicsProofQueries.SweepCapsuleCertified(new(complete, selection), selection, capsule, start, displacement, candidates, new()).Status);

        switch (fault)
        {
            case "missing": records = records[1..]; break;
            case "inward": records[0].minimum.x = 0f; break;
            case "stale": records[0].generation--; break;
        }
        Assert.False(publisher.TryStageRows(records, lease.GeometryGeneration, out var refused));
        Assert.Equal(default, PhysicsProofQueries.SweepCapsuleCertified(new(refused, selection), selection,
            capsule, start, displacement, candidates, new()));
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedProofRefusesForeignWorldAndViewAtSameGeneration(bool siblingView)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var foreign = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle deck = world.AddStatic(Box, Pose.Identity);
        foreign.AddStatic(Box, Pose.Identity);
        using var view = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var sibling = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var lease = world.AcquireQueryReadLease();
        using var foreignLease = foreign.AcquireQueryReadLease();
        Assert.Equal(lease.GeometryGeneration, foreignLease.GeometryGeneration);
        var selected = world.ReadSelectedProof(view, lease);
        var other = siblingView ? world.ReadSelectedProof(sibling, lease) : foreign.ReadSelectedProof(null, foreignLease);

        AssertProof(selected.Read, selected.Selection, selected.Publication, deck, validRead: true, validPublication: true);
        AssertProof(other.Read, selected.Selection, selected.Publication, deck, validRead: false, validPublication: true);
        AssertProof(selected.Read, selected.Selection, other.Publication, deck, validRead: true, validPublication: false);
        if (!siblingView)
        {
            var foreignLeasePublication = new ProofPublication(selected.Read, foreignLease);
            AssertProof(selected.Read, selected.Selection, foreignLeasePublication, deck, validRead: true,
                validPublication: false);
        }
    }

    [NativeFact]
    public void SharedPublicationRejectsARelabelledSiblingLease()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle deck = world.AddStatic(Box, Pose.Identity);
        using var view = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var sibling = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        PhysicsEvidenceRead expectedRead;
        PhysicsSelection expectedSelection;
        using (var ownerLease = world.AcquireQueryReadLease())
        {
            var ownerRead = world.ReadSelectedProof(view, ownerLease);
            (expectedRead, expectedSelection) = (ownerRead.Read, ownerRead.Selection);
            AssertProof(expectedRead, expectedSelection, ownerRead.Publication, deck, true, true);
        }

        using var siblingLease = sibling.AcquireQueryReadLease();
        var siblingRead = world.ReadSelectedProof(sibling, siblingLease);
        Assert.Equal(expectedSelection.Generation, siblingLease.GeometryGeneration);
        AssertProof(siblingRead.Read, siblingRead.Selection, siblingRead.Publication, deck, true, true);
        AssertProof(expectedRead, expectedSelection, new ProofPublication(expectedRead, siblingLease), deck,
            validRead: true, validPublication: false);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedContactsRejectSubstitutedSamplesWithMatchingLeafKeys(bool siblingView)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var foreign = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(Box, Pose.Identity);
        foreign.AddStatic(Box, Pose.Identity);
        using var view = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var sibling = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var lease = world.AcquireQueryReadLease();
        using var foreignLease = foreign.AcquireQueryReadLease();
        var selected = world.ReadSelectedProof(view, lease);
        var other = siblingView ? world.ReadSelectedProof(sibling, lease) : foreign.ReadSelectedProof(null, foreignLease);
        if (siblingView) Assert.Same(selected.Read.Snapshot, other.Read.Snapshot);
        var ownLeaf = Assert.Single(selected.Read.Snapshot!.Leaves.ToArray());
        var otherLeaf = Assert.Single(other.Read.Snapshot!.Leaves.ToArray());
        Assert.Equal(ownLeaf.Key, otherLeaf.Key);
        Assert.Equal(selected.Selection.Generation, other.Selection.Generation);

        var capsule = new CapsuleQueryDimensions(Probe.Radius, Probe.Length);
        var pose = Pose.At(Vector3.UnitY);
        var sentinel = new CapsuleContact { FeatureId = 42 };
        CapsuleContact[] destination = [sentinel];
        int[] candidates = [-1];

        Assert.True(JoltContactEvidence.TryCapture(selected.Read, selected.Selection, capsule, pose, 0.001f,
            candidates, out var ownBatch));
        Assert.True(JoltContactEvidence.TryCapture(other.Read, other.Selection, capsule, pose, 0.001f,
            candidates, out var otherBatch));
        var ownSamples = Assert.Single(ownBatch.Leaves.ToArray());
        var otherSamples = Assert.Single(otherBatch.Leaves.ToArray());
        Assert.Equal(ownSamples.Leaf, otherSamples.Leaf);
        Assert.Equal(ownSamples.Generation, otherSamples.Generation);
        Assert.Equal(ownSamples.Samples.ToArray(), otherSamples.Samples.ToArray());
        Assert.Equal(ownBatch.CertifiedErrorMetres, otherBatch.CertifiedErrorMetres);

        var own = PhysicsProofQueries.QueryCapsuleContacts(selected.Read, selected.Selection, capsule, pose, 0.001f,
            ownBatch, destination, candidates, new());
        Assert.True(own.Complete);
        Assert.Equal(1, own.Written);

        destination[0] = sentinel;
        candidates[0] = -1;
        var substituted = PhysicsProofQueries.QueryCapsuleContacts(selected.Read, selected.Selection, capsule, pose,
            0.001f, otherBatch, destination, candidates, new());
        Assert.False(substituted.Complete);
        Assert.Equal(0, substituted.Written);
        Assert.Equal(sentinel, destination[0]);
        Assert.Equal(-1, candidates[0]);
    }

    [NativeTheory]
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

    private static void AssertProof(in PhysicsEvidenceRead read, in PhysicsSelection selection,
        in ProofPublication publication, StaticHandle deck, bool validRead, bool validPublication)
    {
        var atDeck = Pose.At(Vector3.UnitY);
        var capsule = new CapsuleQueryDimensions(Probe.Radius, Probe.Length);
        var candidates = new int[] { -1 };
        if (validPublication)
        {
            var sweep = PhysicsProofQueries.SweepCapsuleCertified(read, selection, capsule,
                Pose.At(new(0, 2, 0)), new(0, -2, 0), candidates, new());
            Assert.Equal(validRead ? CapsuleSweepStatus.Hit : CapsuleSweepStatus.Unresolved, sweep.Status);

            var contactSentinel = new CapsuleContact { FeatureId = 42 };
            CapsuleContact[] contacts = [contactSentinel];
            PhysicsLeafContacts[] source = [new(selection.Generation, read.Snapshot!.Leaves[0].Key,
                new PhysicsContactSample[] { new(Vector3.UnitY, 0, 0) })];
            var contact = PhysicsProofQueries.QueryCapsuleContacts(read, selection, capsule, atDeck, 0.001f,
                new(read, source, 0), contacts, candidates, new());
            Assert.Equal(validRead, contact.Complete);
            Assert.Equal(validRead ? 1 : 0, contact.Written);
            if (!validRead) Assert.Equal(contactSentinel, contacts[0]);
        }

        var faceSentinel = new CapsuleIncidentFace { FaceId = 42 };
        CapsuleIncidentFace[] faces = [faceSentinel];
        var elementSentinel = new SupportElement { ElementId = 42 };
        SupportElement[] elements = [elementSentinel];
        var memberSentinel = new SupportFootprintMember { ElementId = 42 };
        var members = new SupportFootprintMember[8];
        Array.Fill(members, memberSentinel);
        var addresses = new int[8];
        Array.Fill(addresses, 42);
        var joins = new ulong[8];
        Array.Fill(joins, ulong.MaxValue);
        var proposal = new SupportFootprintProposal(Probe, Pose.At(new(0, 1.125f, 0)), 0.25f);
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, 0.499, 0.501, 0.8f, 0.0001f, proposal, proposal);
        var expected = validRead && validPublication ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unresolved;
        var feature = PhysicsProofQueries.QueryCapsuleFeature(read, selection, publication, deck, Probe, atDeck,
            0.001f, faces, candidates, out int selectedAddress, new(addresses));
        var neighborhood = PhysicsProofQueries.QuerySupportNeighborhood(read, selection, publication, Probe, atDeck,
            0.001f, elements, joins, candidates, new(), new(), new(addresses));
        var footprint = PhysicsProofQueries.QuerySupportFootprint(read, selection, publication, request, members,
            joins, candidates, new(), new(), authored: new(addresses));
        Assert.Equal(expected, feature.Status);
        Assert.Equal(expected, neighborhood.Status);
        Assert.Equal(expected, footprint.Status);
        if (expected == CapsuleFeatureStatus.Complete)
        {
            Assert.Equal(1, feature.Written);
            Assert.Equal(1, neighborhood.Elements);
            Assert.True(footprint.Members > 0);
            return;
        }
        Assert.Equal(-1, selectedAddress);
        Assert.Equal(-1, candidates[0]);
        Assert.Equal(faceSentinel, faces[0]);
        Assert.Equal(elementSentinel, elements[0]);
        Assert.All(members, member => Assert.Equal(memberSentinel, member));
        Assert.All(joins, word => Assert.Equal(ulong.MaxValue, word));
        Assert.All(addresses, address => Assert.Equal(42, address));
    }

    [NativeFact]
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
        using var lease = world.AcquireQueryReadLease();
        var publisher = new JoltEvidencePublisher(world);
        var snapshot = publisher.ReadLive(lease.GeometryGeneration);
        Assert.NotNull(snapshot);
        var selection = new PhysicsSelection(lease.GeometryGeneration, ExcludedStaticBodyIds: new[] { excluded.Value },
            SourceWorld: world, Receiver: world);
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
        Assert.Equal(PhysicsEvidenceStatus.Complete, snapshot.Index.Collect(aperture, selection, candidates, out int count));
        var actual = new int[count];
        for (int i = 0; i < count; i++)
            actual[i] = snapshot.Leaves[candidates[i]].LogicalBodyId;
        Assert.Equal(expected, actual);
    }

    [NativeFact]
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

    [NativeFact]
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
