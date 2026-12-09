using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltProofIntervalTests
{
    private static readonly BoxShape Deck = new(new Vector3(0.5f));
    private static readonly CapsuleShape Probe = new(0.25f, 0.5f);
    private static readonly Pose OnDeck = Pose.At(Vector3.UnitY);
    private static readonly Vector3 Start = new(0, 2, 0);
    private const float Band = 0.001f;

    [Theory, Trait("Category", "Native")]
    [InlineData("sweep")]
    [InlineData("contacts")]
    [InlineData("feature")]
    [InlineData("neighborhood")]
    [InlineData("footprint")]
    [InlineData("capture")]
    public void ExcludedStaticCannotContributeToAViewProof(string proof)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var deck = world.AddStatic(Deck, Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics([deck]);
        using (var ownerLease = world.AcquireQueryReadLease())
            AssertProof(world, ownerLease, deck, proof, included: true);
        using var selectedLease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        AssertProof(view, selectedLease, deck, proof, included: false);
    }

    [Fact, Trait("Category", "Native")]
    public void ContactsUseTheCurrentProbePoseAtTheSameLeaf()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var deck = world.AddStatic(Deck, Pose.Identity);
        AssertContacts(world, deck, OnDeck, included: true);
        AssertContacts(world, deck, Pose.At(new(0.7f, 0.95f, 0)), included: false);
    }

    [Fact, Trait("Category", "Native")]
    public void RebaseCannotReviveAFootprintFromAReleasedLease()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var deck = world.AddStatic(Deck, Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics([]);
        var source = (IPhysicsQueryLeaseSource)view;
        var proof = (IPhysicsSupportFootprint)view;
        var request = FootprintAt(Vector3.Zero);
        var sentinel = new SupportFootprintMember { ElementId = 42 };
        SupportFootprintMember[] members = [sentinel];
        ulong[] joins = [ulong.MaxValue];
        IPhysicsQueryLease oldLease = source.AcquireQueryReadLease();
        SupportFootprintResult oldResult;
        using (oldLease)
        {
            oldResult = proof.QuerySupportFootprint(oldLease, request, members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, oldResult.Status);
            Assert.Equal(1, oldResult.Members);
            Assert.Equal(deck, members[0].Static);
        }

        var origin = new Vector3(8, 4, -8);
        world.Rebase(origin);
        members[0] = sentinel;
        joins[0] = ulong.MaxValue;
        Assert.Throws<ObjectDisposedException>(() => proof.QuerySupportFootprint(oldLease, request, members, joins));
        Assert.Equal(sentinel, members[0]);
        Assert.Equal(ulong.MaxValue, joins[0]);

        using var current = source.AcquireQueryReadLease();
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongLease,
            Assert.Throws<PhysicsEvidenceCurrentnessException>(() => proof.AssertFootprintCurrent(oldResult, current)).Reason);
        var rebased = proof.QuerySupportFootprint(current, FootprintAt(origin), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, rebased.Status);
        Assert.Equal(1, rebased.Members);
        Assert.Equal(deck, members[0].Static);
        Assert.InRange(0.5 - origin.Y, members[0].DiscHeightLower, members[0].DiscHeightUpper);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData("matching selection")]
    [InlineData("omitted exclusion")]
    [InlineData("previous frame")]
    public void CallerBuiltFeatureIsNotCurrentOnAView(string scenario)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var deck = world.AddStatic(Deck, Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics(scenario == "omitted exclusion" ? [deck] : []);
        var capability = (IPhysicsCapsuleFeatures)view;
        var leases = (IPhysicsQueryLeaseSource)view;
        long generation;
        using (var original = leases.AcquireQueryReadLease())
            generation = original.GeometryGeneration;
        var leaf = new InstalledColliderLeaf(deck.Value, 0, 0, Pose.Identity, Deck, default, new(-1), new(1), 0, true);
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(generation, [leaf], [leaf.Key], out var snapshot, world));
        var selection = new PhysicsSelection(generation, SourceWorld: world);
        if (scenario == "previous frame") world.Rebase(new(8, 4, -8));

        using var current = leases.AcquireQueryReadLease();
        var result = PhysicsProofQueries.QueryCapsuleFeature(new(snapshot, selection), deck, Probe, OnDeck,
            Band, 1, new int[1]).Result;
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(1, result.Written);
        var refusal = Assert.Throws<PhysicsEvidenceCurrentnessException>(
            () => capability.AssertFeatureCurrent(result, current));
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongReceiver, refusal.Reason);
    }

    private static void AssertProof(IPhysicsWorld receiver, IPhysicsQueryLease lease, StaticHandle deck, string proof,
        bool included)
    {
        switch (proof)
        {
            case "sweep":
                var sweep = ((IPhysicsCapsuleSweep)receiver).SweepCapsuleCertified(Probe, Pose.At(Start), -Start);
                Assert.Equal(included ? CapsuleSweepStatus.Hit : CapsuleSweepStatus.Clear, sweep.Status);
                if (included) Assert.InRange(1, sweep.ClearThroughDistance, sweep.ImpactDistance!.Value);
                else Assert.Equal(Start.Length(), sweep.ClearThroughDistance);
                break;
            case "contacts":
                AssertContacts((IPhysicsCapsuleContacts)receiver, deck, OnDeck, included);
                break;
            case "feature":
                var faceSentinel = new CapsuleIncidentFace { FaceId = 42 };
                CapsuleIncidentFace[] faces = [faceSentinel];
                var feature = ((IPhysicsCapsuleFeatures)receiver).QueryCapsuleFeature(lease, deck, Probe, OnDeck, Band, faces);
                Assert.Equal(included ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unavailable, feature.Status);
                Assert.Equal(included ? 1 : 0, feature.Written);
                if (!included) Assert.Equal(faceSentinel, faces[0]);
                break;
            case "neighborhood":
                var elementSentinel = new SupportElement { ElementId = 42 };
                SupportElement[] elements = [elementSentinel];
                ulong[] neighborhoodJoins = [ulong.MaxValue];
                var neighborhood = ((IPhysicsSupportNeighborhood)receiver).QuerySupportNeighborhood(lease, Probe, OnDeck,
                    Band, elements, neighborhoodJoins);
                Assert.Equal(CapsuleFeatureStatus.Complete, neighborhood.Status);
                Assert.Equal(included ? 1 : 0, neighborhood.Elements);
                if (included) Assert.Equal(deck, elements[0].Static);
                else
                {
                    Assert.Equal(elementSentinel, elements[0]);
                    Assert.Equal(ulong.MaxValue, neighborhoodJoins[0]);
                }
                break;
            case "footprint":
                var memberSentinel = new SupportFootprintMember { ElementId = 42 };
                SupportFootprintMember[] members = [memberSentinel];
                ulong[] footprintJoins = [ulong.MaxValue];
                var footprint = ((IPhysicsSupportFootprint)receiver).QuerySupportFootprint(lease, FootprintAt(Vector3.Zero),
                    members, footprintJoins);
                Assert.Equal(CapsuleFeatureStatus.Complete, footprint.Status);
                Assert.Equal(included ? 1 : 0, footprint.Members);
                if (included) Assert.Equal(deck, members[0].Static);
                else
                {
                    Assert.Equal(memberSentinel, members[0]);
                    Assert.Equal(ulong.MaxValue, footprintJoins[0]);
                }
                break;
            case "capture":
                bool visited = false;
                var capture = ((IPhysicsStaticEvidence)receiver).CaptureStaticEvidence(lease, new(-1), new(1), 8,
                    (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> _) =>
                    {
                        Assert.Equal(deck, face.Static);
                        visited = true;
                        return true;
                    });
                Assert.Equal(PhysicsEvidenceStatus.Complete, capture);
                Assert.Equal(included, visited);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(proof));
        }
    }

    private static void AssertContacts(IPhysicsCapsuleContacts receiver, StaticHandle deck, Pose pose, bool included)
    {
        var sentinel = new CapsuleContact { FeatureId = 42 };
        CapsuleContact[] contacts = [sentinel];
        var result = receiver.QueryCapsuleContacts(Probe, pose, Band, contacts);
        Assert.True(result.Complete);
        Assert.Equal(included ? 1 : 0, result.Written);
        if (included)
        {
            Assert.Equal(deck.Value, contacts[0].BodyHandle);
            Assert.Equal(Vector3.UnitY, contacts[0].Normal);
            Assert.InRange(MathF.Abs(contacts[0].Separation), 0, result.CertifiedErrorMetres);
        }
        else Assert.Equal(sentinel, contacts[0]);
    }

    private static SupportFootprintRequest FootprintAt(Vector3 origin)
    {
        var proposal = new SupportFootprintProposal(Probe, Pose.At(new Vector3(0, 1.125f, 0) - origin), 0.25f);
        return new(new(-origin.X, -origin.Z), 0.25f, 0.499 - origin.Y, 0.501 - origin.Y,
            0.8f, 0.0001f, proposal, proposal);
    }
}
