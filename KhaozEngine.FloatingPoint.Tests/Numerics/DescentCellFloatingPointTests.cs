using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Numerics;

[Collection("AllocSensitive")]
public class DescentCellFloatingPointTests
{
    [Fact]
    [Trait("Issue", "2441")]
    public void AxisClippingKeepsSubnormalVerticesOnTheCorrectSidesUnderChangedControls()
    {
        double negativeTiny = BitConverter.Int64BitsToDouble(long.MinValue | 1);
        PhysicsEvidencePoint[] points = [new(negativeTiny, 0, 0.25), new(0.75, 1, 0.25), new(0.25, 2, 0.75)];
        List<DescentPoint> nearest, flushed, upward;
        using (var environment = WaterFloatingPointEnvironment.Capture())
        {
            Assert.NotNull(environment);
            Assert.True(environment.SetNearest());
            nearest = Clip();
            Assert.True(environment.Set("flush-input") || environment.Set("flush-output"));
            flushed = Clip();
            Assert.True(environment.Set("up"));
            upward = Clip();
        }

        Assert.Equal(4, nearest.Count);
        Assert.Equal(nearest, flushed);
        Assert.Equal(nearest, upward);

        List<DescentPoint> Clip() => DescentCellClipper.Clip(points, 0, 0, 1, 1, allowContained: false, out _);
    }
}
