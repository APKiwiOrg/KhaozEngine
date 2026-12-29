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
}
