using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class SupportDecisionOracleTests
{
    [Fact]
    public void CompleteCurvedEvidenceMustPublishTheTangentInReach()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        var owner = world.AddStatic(new SphereShape(0.5f), Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        var pose = Pose.At(new(0, 0.625f, 0));
        var question = new SupportEquivalenceQueryAnchor("sphere", pose, 0.125f, 0, 0.0001f,
            Vector2.Zero, 0.8f, 0.5f, null, "");
        var result = SupportNeighborhoodResult.Completed(world, read, 0);
        var tangent = new OracleTangent(owner, 0, OracleSurface.Round, default, new(0, 1, 0), 0.5, 0);
        var audited = SupportDecisionOracle.Curved(question, [tangent], world, read, result, [], []);

        Assert.NotNull(audited.NumericFailure);
    }
}
