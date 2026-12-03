using System;
using System.Numerics;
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
        StaticHandle other = default;
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true,
            prepareFeatureWorld: world => other = world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(10, 0, 0))));
        var faces = new CapsuleIncidentFace[256];
        var elements = new SupportElement[256];
        var joins = new ulong[1024];
        int indexedRows = 0, featureRows = 0;
        anchors.GenerateScenes((query, scene, lease) =>
        {
            var world = Assert.IsType<JoltPhysicsWorld>(scene.Receiver);
            StaticHandle? target = query.TargetId.HasValue ? scene.CandidateHandle!.Value : null;
            bool audited = false;
            var previous = PhysicsCandidateIndex.ExchangeAudit((installed, indexed, actual, linear) =>
            {
                Assert.Equal(!target.HasValue, indexed);
                Assert.Equal(linear.Status, actual.Status);
                Assert.Equal(linear.Required, actual.Required);
                Assert.True(linear.Ordinals.SequenceEqual(actual.Ordinals), query.Row);
                if (target is { } selected)
                {
                    Assert.Equal(2, installed.Length);
                    Assert.True(installed[0].LogicalBodyId == other.Value ||
                        installed[1].LogicalBodyId == other.Value, query.Row);
                    Assert.Equal(PhysicsEvidenceStatus.Complete, actual.Status);
                    Assert.Equal(1, actual.Ordinals.Length);
                    Assert.Equal(selected.Value, installed[actual.Ordinals[0]].LogicalBodyId);
                }
                audited = true;
            });
            try
            {
                var probe = new CapsuleShape(query.Radius, query.Length);
                if (target is { } selected)
                {
                    world.QueryCapsuleFeature(lease, selected, probe, query.Pose, query.Band,
                        faces, QueryFilter.StaticsOnly);
                    featureRows++;
                }
                else
                {
                    world.QuerySupportNeighborhood(lease, probe, query.Pose, query.Band,
                        elements, joins, QueryFilter.StaticsOnly);
                    indexedRows++;
                }
                Assert.True(audited, query.Row);
            }
            finally { PhysicsCandidateIndex.ExchangeAudit(previous); }
        });
        anchors.Complete();
        Assert.Equal(144, featureRows);
        Assert.Equal(1808, indexedRows);
    }
}
