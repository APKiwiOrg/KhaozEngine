using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

[Collection("AllocSensitive")]
[Trait("Issue", "2086")]
public sealed class ArrivalGroundRangeAllocationTests
{
    [JoltArrivalFact]
    [Trait("Category", "PhysicsParity")]
    public void WarmCertifiedPreviewCapturesStaticEvidenceWithoutAllocation()
    {
        using var scene = new FlatArrivalScene(world: PhysicsBackendWorlds.Create(true, Vector3.Zero));
        var tuning = scene.Tuning;
        var body = new MoveState { Position = new(0, tuning.CapsuleHalfHeight, 0), Grounded = true };
        const float dt = .025f;
        var predicted = scene.Context.Step(body, Vector2.UnitX, false, dt, tuning);
        Assert.True(predicted.SupportGranted);
        using (var prime = scene.Context.OpenGroundRangePreview(body, predicted, tuning, false, dt))
            Assert.NotNull(prime);

        long before = 0, bytes = -1;
        bool certified;
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (phase != ContactAllocationPhase.GroundRangeEvidence) return;
            if (entering) before = GC.GetAllocatedBytesForCurrentThread();
            else bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        });
        try
        {
            using var region = AllocationRegion.Start(nameof(WarmCertifiedPreviewCapturesStaticEvidenceWithoutAllocation));
            using var preview = scene.Context.OpenGroundRangePreview(body, predicted, tuning, false, dt);
            certified = preview is not null;
        }
        finally { ContactAllocationDiagnostics.Exchange(prior); }

        Assert.True(certified);
        Assert.True(bytes >= 0, "The live preview did not reach static evidence capture.");
        Assert.True(bytes == 0, $"The warmed ground-range capture allocated {bytes} bytes.");
    }

    private sealed class JoltArrivalFactAttribute : FactAttribute
    {
        public JoltArrivalFactAttribute()
        {
            if (!PhysicsBackendWorlds.CandidateEnabled) Skip = "Set KE_NATIVE_PHYSICS=1 to run Jolt arrival tests.";
        }
    }
}
