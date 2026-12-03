using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class D3D11TextureUploadTests
{
    [Fact]
    public void StagingUploadWritesTheSelectedSubresourceAtTheMappedPitch()
    {
        using var memory = new FakeD3D11StagingMemory { RowPitch = 64 };
        using var texture = new FakeStagingTexture(width: 8, height: 8, mipLevels: 2);
        var staging = new D3D11StagingAccess(memory, new object());
        byte[] data = [1, 2, 3, 4, 5, 6, 7, 8, 11, 12, 13, 14, 15, 16, 17, 18];
        Array.Fill(memory.Bytes, (byte)0xee);

        staging.UpdateTexture(texture, data, 1, 1, 2, 2, mipLevel: 1, arrayLayer: 1);

        byte[] expected = new byte[256];
        Array.Fill(expected, (byte)0xee);
        data.AsSpan(0, 8).CopyTo(expected.AsSpan(68, 8));
        data.AsSpan(8, 8).CopyTo(expected.AsSpan(132, 8));
        Assert.Equal(expected, memory.Bytes);
        Assert.Equal((texture.MapTarget, 3, GpuMapMode.Write), memory.LastTextureMap);
        Assert.Equal(3, memory.LastTextureUnmap);
        Assert.False(memory.IsMapped(texture.MapTarget));
    }

    [Fact]
    public void NonStagingUploadKeepsTheNativeSubresourceUpdate()
    {
        using var memory = new FakeD3D11StagingMemory();
        using var texture = new FakeStagingTexture(width: 8, height: 8, mappable: false, mipLevels: 2);
        var staging = new D3D11StagingAccess(memory, new object());
        byte[] data = [3, 5, 7, 11];

        staging.UpdateTexture(texture, data, 2, 1, 1, 1, mipLevel: 1, arrayLayer: 2);

        var update = Assert.IsType<FakeD3D11StagingMemory.TextureUpdate>(memory.LastTextureUpdate);
        Assert.Same(texture.MapTarget, update.Target);
        Assert.Equal(5, update.Subresource);
        Assert.Equal((2u, 1u, 1u, 1u), (update.X, update.Y, update.Width, update.Height));
        Assert.Equal(data, update.Data);
    }

    [Fact]
    public void StagingUploadRefusesAnExistingMapWithoutChangingItsBytes()
    {
        using var memory = new FakeD3D11StagingMemory();
        using var texture = new FakeStagingTexture();
        var staging = new D3D11StagingAccess(memory, new object());
        _ = staging.Map(texture, GpuMapMode.Read);

        try
        {
            var refusal = Assert.Throws<GpuStagingMapStateException>(
                () => staging.UpdateTexture(texture, [1, 2, 3, 4], 0, 0, 1, 1, 0, 0));
            Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, refusal.Reason);
            Assert.Equal(GpuBackendKind.Direct3D11Native, refusal.Backend);
            Assert.Equal(GpuMapMode.Read, refusal.ExistingMode);
            Assert.Equal(GpuMapMode.Write, refusal.RequestedMode);
            Assert.Equal(new byte[256], memory.Bytes);
            Assert.True(memory.IsMapped(texture.MapTarget));
        }
        finally
        {
            staging.Unmap(texture);
        }
    }

    [Fact]
    public void ShortStagingUploadRefusesThePayload()
    {
        using var memory = new FakeD3D11StagingMemory();
        using var texture = new FakeStagingTexture();
        var staging = new D3D11StagingAccess(memory, new object());

        Assert.Throws<ArgumentException>("data",
            () => staging.UpdateTexture(texture, [1, 2, 3], 0, 0, 1, 1, 0, 0));
        Assert.Equal(new byte[256], memory.Bytes);
    }

    [Fact]
    public void RejectedMappedPitchReleasesTheWriteMap()
    {
        using var memory = new FakeD3D11StagingMemory { RowPitch = 4 };
        using var texture = new FakeStagingTexture();
        var staging = new D3D11StagingAccess(memory, new object());

        Assert.Throws<ArgumentOutOfRangeException>("width",
            () => staging.UpdateTexture(texture, [1, 2, 3, 4], 1, 0, 1, 1, 0, 0));
        Assert.False(memory.IsMapped(texture.MapTarget));
        Assert.Equal(new byte[256], memory.Bytes);

        memory.RowPitch = 64;
        staging.UpdateTexture(texture, [1, 2, 3, 4], 1, 0, 1, 1, 0, 0);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, memory.Bytes.AsSpan(4, 4).ToArray());
    }
}
