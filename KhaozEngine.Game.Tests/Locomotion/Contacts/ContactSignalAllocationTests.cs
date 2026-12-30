using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.ContactControllerTests;
using static KhaozEngine.Tests.Locomotion.Contacts.FootSupportScenes;

namespace KhaozEngine.Tests.Locomotion.Contacts;

[Collection("AllocSensitive")]
public class ContactSignalAllocationTests
{
    [Theory]
    [InlineData(SceneVariant.Box)]
    [InlineData(SceneVariant.Mesh)]
    public void WarmSignalResolveAllocatesNothing(SceneVariant variant)
    {
        using var g = new Ground(Staircase(variant, 8, 0.18f, 0.28f), Abyss);
        var feet = new Vector3(0.5f, 0.36f, 0);
        MoveState input = Standing(feet) with { ClimbRate = 1.75f, ClimbRateEwma = 1.75f };
        Vector2 travel = 0.2f * Vector2.UnitX;
        float cosGate = MathF.Cos(Banded);
        SupportSample axisSupport = FootSupport.Find(g.Height, g.Normal, g.World, g.Lease,
            new FootSupportQuery(new Vector2(feet.X, feet.Z), feet.Y, 0.2f, Tuning.StepHeight, Tuning.StepHeight,
                cosGate));
        GroundSignals.Resolve(input, 0, 0, false, false, 0f, travel, feet, axisSupport, true, Dt, Tuning, 0.2f, cosGate,
            DryQueries.For(g.Height, g.Normal, g.World, g.Lease, Tuning));
        GroundSignals.Resolve(input, 0, 0, false, false, 0f, travel, feet, axisSupport, true, Dt, Tuning, 0.2f, cosGate,
            DryQueries.For(g.Height, g.Normal, g.World, g.Lease, Tuning));

        (float ClimbRate, float Ewma, float StepDeltaY) result = default;
        long allocated = AllocationMeasurement.Measure(nameof(WarmSignalResolveAllocatesNothing), () =>
            result = GroundSignals.Resolve(input, 0, 0, false, false, 0f, travel, feet, axisSupport, true, Dt, Tuning, 0.2f,
                cosGate, DryQueries.For(g.Height, g.Normal, g.World, g.Lease, Tuning)));

        Assert.Equal(0, allocated);
        Assert.True(result.ClimbRate > 0);
    }
}
