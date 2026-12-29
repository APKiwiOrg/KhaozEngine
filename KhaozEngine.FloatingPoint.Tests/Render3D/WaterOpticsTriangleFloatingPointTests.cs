using System;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterOpticsTriangleFloatingPointTests
{
    [Fact]
    [Trait("Issue", "2423")]
    public void SubnormalDepthJumpSurvivesInputFlushing()
    {
        WaterOpticsTriangle[] triangles = WaterOpticsSubnormalBed.Triangles();
        int bits;
        using (var environment = WaterFloatingPointEnvironment.Capture())
        {
            Assert.NotNull(environment);
            Assert.True(environment.Set("flush-input") || environment.Set("flush-output"));
            var field = new WaterOpticsTriangleField(Vector2.One, 1, 1, triangles, [new(Vector2.Zero, Vector2.One)]);
            bits = BitConverter.SingleToInt32Bits(field.ReconstructionErrorBoundMetres);
        }
        Assert.Equal(1, bits);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void SlopedBedErrorBoundSurvivesUpwardRounding()
    {
        var size = new Vector2(3, 2);
        Vector3 a = Vector3.Zero, b = new(3, .125f, 0), c = new(3, .25f, 2), d = new(0, .125f, 2);
        WaterOpticsTriangle[] triangles = [new(a, b, c), new(a, c, d)];
        WaterOpticsRectangle[] certificates = [new(Vector2.Zero, size)];

        int nearest, upward;
        using (var environment = WaterFloatingPointEnvironment.Capture())
        {
            Assert.NotNull(environment);
            Assert.True(environment.SetNearest());
            nearest = ErrorBoundBits();
            Assert.True(environment.Set("up"));
            upward = ErrorBoundBits();
        }
        Assert.Equal(nearest, upward);

        int ErrorBoundBits() =>
            BitConverter.SingleToInt32Bits(
                new WaterOpticsTriangleField(size, 1, 1, triangles, certificates).ReconstructionErrorBoundMetres);
    }
}
