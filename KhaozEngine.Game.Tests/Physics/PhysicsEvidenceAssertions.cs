using System;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

internal static class PhysicsEvidenceAssertions
{
    internal static void Refuses(PhysicsEvidenceCurrentnessFailure reason, Action check)
    {
        var refusal = Assert.Throws<PhysicsEvidenceCurrentnessException>(check);
        Assert.Equal(reason, refusal.Reason);
    }
}
