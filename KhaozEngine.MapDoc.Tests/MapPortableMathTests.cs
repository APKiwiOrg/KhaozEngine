using System;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class MapPortableMathTests
{
    [Theory]
    [InlineData(0.16634111106395721f, 0x3f7c776bu, 0xbe298c83u)]
    [InlineData(0.8712726831436157f, 0x3f24d391u, 0xbf43e0ceu)]
    public void AuthoredPose_UsesCorrectlyRoundedSingleYaw(float yaw, uint x, uint z)
    {
        var point = new MapTransform(Vector3.Zero, yaw, 1).TransformPoint(Vector3.UnitX);

        Assert.Equal(x, BitConverter.SingleToUInt32Bits(point.X));
        Assert.Equal(z, BitConverter.SingleToUInt32Bits(point.Z));
    }

    [Theory]
    [InlineData(0.928721754657199, 0x3fe329d896d19f87ul, 0xbfe9a09ae40d0e82ul)]
    [InlineData(0.7924022852376408, 0x3fe677e7a0503cb9ul, 0xbfe6c90c6d373536ul)]
    public void ComposedPrefabPose_UsesCorrectlyRoundedDoubleYaw(double yaw, ulong x, ulong z)
    {
        var world = MapEffectiveTransform.Compose(new(0, 0, 0, yaw, 1), new MapEffectiveTransform(1, 0, 0, 0, 1));

        Assert.Equal(x, BitConverter.DoubleToUInt64Bits(world.X));
        Assert.Equal(z, BitConverter.DoubleToUInt64Bits(world.Z));
    }
}
