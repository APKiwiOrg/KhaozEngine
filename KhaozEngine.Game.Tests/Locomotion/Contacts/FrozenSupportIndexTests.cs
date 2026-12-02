using System;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class FrozenSupportIndexTests
{
    [NativePhysicsFact, Trait("Category", "PhysicsParity")]
    public void FrozenSupportQueriesKeepLinearAdmissionAndLeafOrder()
    {
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        int indexedRows = 0, featureRows = 0;
        anchors.GenerateScenes((query, scene, lease) =>
        {
            var world = Assert.IsType<JoltPhysicsWorld>(scene.Receiver);
            bool feature = query.TargetId.HasValue;
            PhysicsAabb bounds = feature ? PhysicsAabb.AllFinite :
                SupportNeighborhoodProof.CandidateBounds(new CapsuleShape(query.Radius, query.Length), query.Pose, query.Band);
            bool audited = false;
            var previous = PhysicsCandidateIndex.ExchangeAudit((_, indexed, actual, linear) =>
            {
                Assert.Equal(!feature, indexed);
                Assert.Equal(linear.Status, actual.Status);
                Assert.Equal(linear.Required, actual.Required);
                Assert.True(linear.Ordinals.SequenceEqual(actual.Ordinals), query.Row);
                audited = true;
            });
            try
            {
                Span<int> candidates = stackalloc int[32];
                world.CollectLiveCandidatesForTests(lease, bounds, QueryFilter.StaticsOnly, candidates, out _);
                Assert.True(audited, query.Row);
                if (feature) featureRows++;
                else indexedRows++;
            }
            finally { PhysicsCandidateIndex.ExchangeAudit(previous); }
        });
        anchors.Complete();
        Assert.Equal(144, featureRows);
        Assert.Equal(1808, indexedRows);
    }
}
