using System;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

internal static class PhysicsEvidenceAssertions
{
    internal static void Refuses(IPhysicsWorld owner, PhysicsEvidenceCurrentnessFailure reason, Action check)
    {
        var refusal = Assert.ThrowsAny<InvalidOperationException>(check);
        if (owner is JoltPhysicsWorld)
            Assert.Equal(reason, Assert.IsType<PhysicsEvidenceCurrentnessException>(refusal).Reason);
    }
}
