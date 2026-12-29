using System;
using KhaozEngine.Primitives.Internal;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Numerics;

[Collection("AllocSensitive")]
public class ExactFractionFloatingPointTests
{
    [Fact]
    [Trait("Issue", "2441")]
    public void Binary64ExactOrderingSurvivesFlushingAndRoundingControls()
    {
        double tiny = BitConverter.Int64BitsToDouble(1);
        double near = BitConverter.Int64BitsToDouble(0x3ff0000000000001);
        (ExactFraction Positive, ExactFraction Sum, ExactFraction Residual) nearest, flushed, upward;
        using (var environment = WaterFloatingPointEnvironment.Capture())
        {
            Assert.NotNull(environment);
            Assert.True(environment.SetNearest());
            nearest = Evaluate();
            Assert.True(environment.Set("flush-input") || environment.Set("flush-output"));
            flushed = Evaluate();
            Assert.True(environment.Set("up"));
            upward = Evaluate();
        }

        Assert.True(nearest.Positive.CompareTo(default) > 0);
        Assert.Equal(ExactFraction.From(BitConverter.Int64BitsToDouble(2)), nearest.Sum);
        Assert.Equal(ExactFraction.From(Math.ScaleB(1, -52)), nearest.Residual);
        Assert.Equal(nearest, flushed);
        Assert.Equal(nearest, upward);

        (ExactFraction Positive, ExactFraction Sum, ExactFraction Residual) Evaluate()
        {
            var positive = ExactFraction.From(tiny);
            return (positive, positive + positive, ExactFraction.From(near) - 1);
        }
    }
}
