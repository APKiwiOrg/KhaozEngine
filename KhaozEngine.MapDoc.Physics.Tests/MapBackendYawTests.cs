using System;
using KhaozEngine.MapDoc.Physics;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

public sealed class MapBackendYawTests
{
    [Theory]
    [InlineData(1.6178929335855436, 0x3f393b40u, 0x3f30b4f4u)]
    [InlineData(1.9129352715727332, 0x3f513170u, 0x3f138f9du)]
    public void BackendPose_RoundsPortableDoubleHalfYawToSingle(double yaw, uint y, uint w)
    {
        var rotation = MapBackendPoseAdapter.Pose(new(0, 0, 0, yaw, 1), default).Orientation;

        Assert.Equal(y, BitConverter.SingleToUInt32Bits(rotation.Y));
        Assert.Equal(w, BitConverter.SingleToUInt32Bits(rotation.W));
    }
}
