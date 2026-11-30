using System;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class FrozenSupportIndexTests
{
    [SpikeCandidateFact]
    public void FrozenSupportQueriesKeepLinearAdmissionAndLeafOrder()
    {
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        anchors.GenerateScenes((query, scene, lease) =>
        {
            var world = Assert.IsType<JoltPhysicsWorld>(scene.Receiver);
            var snapshot = world.ReadProofSnapshot(lease);
            Assert.NotNull(snapshot);
            Assert.True(snapshot.Index.IsIndexed);
            var selection = new PhysicsSelection(lease.GeometryGeneration, QueryFilter.StaticsOnly)
            {
                StaticTarget = query.TargetId.HasValue ? scene.CandidateHandle!.Value.Value : null,
            };
            var bounds = query.TargetId.HasValue ? PhysicsAabb.AllFinite :
                SupportNeighborhoodProof.CandidateBounds(new CapsuleShape(query.Radius, query.Length), query.Pose, query.Band);

            var indexed = new int[snapshot.Leaves.Length];
            var linear = new int[indexed.Length];
            Array.Fill(indexed, -1);
            Array.Fill(linear, -1);
            var expected = snapshot.Index.CollectLinear(bounds, selection, linear, out int expectedCount);
            var actual = snapshot.Index.Collect(bounds, selection, indexed, out int actualCount);

            Assert.Equal(expected, actual);
            Assert.Equal(expectedCount, actualCount);
            Assert.Equal(linear, indexed);
        });
        anchors.Complete();
    }
}
