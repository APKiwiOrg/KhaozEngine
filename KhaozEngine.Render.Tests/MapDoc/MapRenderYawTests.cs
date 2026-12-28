using System;
using KhaozEngine.MapDoc.Render3D;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class MapRenderYawTests
{
    [Theory]
    [InlineData(0.8089464667927718, 0x3f30b4f4u, 0x3f393b40u)]
    [InlineData(0.9564676357863666, 0x3f138f9du, 0x3f513170u)]
    public void RenderMatrix_RoundsPortableDoubleYawToSingle(double yaw, uint cosine, uint sine)
    {
        var matrix = MapRenderTransform.ToLocal(new(0, 0, 0, yaw, 1), default);

        Assert.Equal(cosine, BitConverter.SingleToUInt32Bits(matrix.M11));
        Assert.Equal(sine, BitConverter.SingleToUInt32Bits(matrix.M31));
    }
}
