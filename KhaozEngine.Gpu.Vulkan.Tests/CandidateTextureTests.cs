using System;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void SampledTextureUploadReachesRgbaReadback()
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            3, 2, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        byte[] pixels =
        [
            1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255,
            10, 11, 12, 255, 13, 14, 15, 255, 16, 17, 18, 255,
        ];
        device.UpdateTexture(texture, pixels, 0, 0, 3, 2);
        byte[] expected = (byte[])pixels.Clone();
        Array.Clear(pixels);

        Assert.Equal(expected, GpuReadback.ToRgba(device, texture, 3, 2));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task FencedTextureMapValidatesUsageWhileSubmissionOwnsDevice()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        var description = GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.Sampled);
        using var texture = device.Factory.CreateTexture(description);
        using var staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, description.Format, GpuTextureUsage.Staging));
        using var fence = device.Factory.CreateFence();
        using var commands = device.Factory.CreateCommandList();
        device.UpdateTexture(texture, [21, 34, 55, 255], 0, 0, 1, 1);
        commands.Begin();
        commands.CopyTexture(texture, staging);
        commands.End();

        fixture.Invoke(CandidateFixture.Command.HoldSubmit);
        Task submission = Task.Run(() => device.Submit(commands, fence));
        fixture.Invoke(CandidateFixture.Command.AwaitSubmit);
        Exception? invalid;
        Exception? busy;
        try
        {
            invalid = Record.Exception(() => { _ = readback.MapForRead(texture, fence); });
            busy = Record.Exception(() => { _ = readback.MapForRead(staging, fence); });
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseSubmit);
            await submission;
        }

        var usage = Assert.IsType<GpuStagingMapArgumentException>(invalid);
        Assert.Equal(GpuStagingMapRefusal.StagingUsageRequired, usage.Reason);
        Assert.Equal(GpuTextureUsage.Staging, usage.RequiredTextureUsage);
        Assert.Equal("texture", usage.ResourceKind);
        var completion = Assert.IsType<GpuStagingMapStateException>(busy);
        Assert.Equal(GpuStagingMapRefusal.CompletionNotSignaled, completion.Reason);
        Assert.Equal(nameof(IGpuFencedReadback.MapForRead), completion.Command);
        device.WaitForIdle();
        MappedData map = readback.MapForRead(staging, fence);
        try
        {
            Assert.NotEqual(IntPtr.Zero, map.Data);
            Assert.Equal((byte)21, System.Runtime.InteropServices.Marshal.ReadByte(map.Data));
        }
        finally
        {
            device.Unmap(staging);
        }
        AssertValidated(device);
    }

    [NativeFact]
    public void SamplerFactoryAcceptsAFilteredSamplerWithIndependentAddressModes()
    {
        using var device = Open();
        using var sampler = device.Factory.CreateSampler(new(GpuSamplerFilter.MinLinearMagLinearMipLinear,
            GpuSamplerAddress.Mirror, GpuSamplerAddress.Clamp, GpuSamplerAddress.Border));
        AssertValidated(device);
    }
}
