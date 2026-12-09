using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportFootprintProofReuseViewTests
{
    [Fact]
    public void SelectedViewPublishesUnderItsNewLeaseOnly()
    {
        using var fixture = new SupportFootprintProofReuseFixture();
        using var view = fixture.Physics.CreateQueryViewExcludingStatics([]);
        var capability = (IPhysicsSupportFootprint)view;
        using var firstLease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var first = capability.QuerySupportFootprint(firstLease, fixture.Request, fixture.Members, fixture.Joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, first.Status);
        Assert.True(first.Members > 0);
        var expected = fixture.Bits(first);
        firstLease.Dispose();
        using var next = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var result = capability.QuerySupportFootprint(next, fixture.Request, fixture.Members, fixture.Joins);
        Assert.Equal(expected, fixture.Bits(result));
        Assert.Same(view, result.QueryWorld);
        Assert.Same(fixture.Physics, result.SourceWorld);
        Assert.Same(next, result.Lease);
        capability.AssertFootprintCurrent(result, next);
        var refusal = Assert.Throws<PhysicsEvidenceCurrentnessException>(() => capability.AssertFootprintCurrent(first, next));
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongLease, refusal.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForwardedQueryConsumesJoinModeExactlyOnce(bool throwInserted)
    {
        using var fixture = new SupportFootprintProofReuseFixture();
        fixture.Physics.AddStatic(new BoxShape(new(0.08f, 0.1f, 0.08f)), Pose.At(new(0, 0.1f, 0)));
        using var view = fixture.Physics.CreateQueryViewExcludingStatics([]);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var capability = (IPhysicsSupportFootprint)view;
        byte[] full = Read(false);
        var fullJoins = (ulong[])fixture.Joins.Clone();
        byte[] certification = Read(true);
        Assert.NotEqual(full, certification);
        Assert.NotEqual(fullJoins, fixture.Joins);
        var forwarder = new ForwardingFootprint(capability) { ThrowInserted = throwInserted };
        using (SupportCertificationJoins.Arm())
        {
            var result = forwarder.QuerySupportFootprint(lease, fixture.Request, fixture.Members, fixture.Joins);
            Assert.Equal(full, SupportFootprintProofReuseFixture.SerializePayloadBits(result, fixture.Members, fixture.Joins));
            if (throwInserted) Assert.Null(forwarder.InsertedPayload);
            else Assert.Equal(certification, forwarder.InsertedPayload);
        }
        Assert.Equal(certification, Read(true));
        Assert.Equal(full, Read(false));

        byte[] Read(bool armed)
        {
            SupportFootprintResult result;
            if (armed)
            {
                using (SupportCertificationJoins.Arm())
                    result = capability.QuerySupportFootprint(lease, fixture.Request, fixture.Members, fixture.Joins);
            }
            else result = capability.QuerySupportFootprint(lease, fixture.Request, fixture.Members, fixture.Joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            return SupportFootprintProofReuseFixture.SerializePayloadBits(result, fixture.Members, fixture.Joins);
        }
    }

    sealed class ForwardingFootprint(IPhysicsSupportFootprint target) : IPhysicsSupportFootprint
    {
        internal bool ThrowInserted;
        internal byte[]? InsertedPayload;

        public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
            Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default)
        {
            var insertedMembers = new SupportFootprintMember[256];
            var insertedJoins = new ulong[1024];
            InsertedPayload = null;
            if (ThrowInserted)
            {
                var captured = request;
                Assert.Throws<ArgumentException>(() => target.QuerySupportFootprint(lease, captured, insertedMembers,
                    insertedJoins, new(Layers: 1)));
            }
            else
            {
                var inserted = target.QuerySupportFootprint(lease, request, insertedMembers, insertedJoins);
                InsertedPayload = SupportFootprintProofReuseFixture.SerializePayloadBits(inserted, insertedMembers, insertedJoins);
            }
            return target.QuerySupportFootprint(lease, request, members, joins, filter);
        }

        public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
            target.AssertFootprintCurrent(result, lease);
    }
}
