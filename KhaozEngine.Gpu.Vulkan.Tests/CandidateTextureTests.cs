using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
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
        var shortUpload = Assert.Throws<ArgumentException>(
            () => device.UpdateTexture(texture, pixels[..^1], 0, 0, 3, 2));
        Assert.Equal("data", shortUpload.ParamName);
        device.UpdateTexture(texture, pixels, 0, 0, 3, 2);
        byte[] expected = (byte[])pixels.Clone();
        Array.Clear(pixels);

        Assert.Equal(expected, GpuReadback.ToRgba(device, texture, 3, 2));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void OrdinaryTextureReadMapDrainsSubmittedWork()
    {
        using var device = Open();
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var commands = device.Factory.CreateCommandList();
        RecordTextureUpload(device, commands, staging);
        device.Submit(commands);

        Assert.Equal((byte)21, ReadTexture(device, staging, device.Map(staging, GpuMapMode.Read)));
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignaledFenceAllowsReadbackWhileAnotherDrainWaits(bool texture)
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var stagingTexture = texture ? CreateTexture(device, GpuTextureUsage.Staging) : null;
        using var laterTexture = texture ? CreateTexture(device, GpuTextureUsage.Staging) : null;
        using var stagingBuffer = texture ? null : Staging(device);
        using var laterBuffer = texture ? null : Staging(device);
        using var completion = device.Factory.CreateFence();
        using var laterCompletion = device.Factory.CreateFence();
        using var commands = device.Factory.CreateCommandList();
        if (texture) RecordTextureUpload(device, commands, stagingTexture!);
        else RecordTransfer(device, stagingBuffer!, commands);
        device.Submit(commands, completion);
        device.WaitForIdle();
        Assert.True(completion.Signaled);

        if (texture) RecordTextureUpload(device, commands, laterTexture!);
        else RecordTransfer(device, laterBuffer!, commands);
        device.Submit(commands, laterCompletion);
        fixture.Invoke(CandidateFixture.Command.HoldBlockingWait);
        Task drain = Task.Run(device.WaitForIdle);
        fixture.Invoke(CandidateFixture.Command.AwaitBlockingWait);
        try
        {
            if (texture)
            {
                var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
                Assert.Equal((byte)21, ReadTexture(device, stagingTexture!, readback.MapForRead(stagingTexture!, completion)));
                var pending = Assert.Throws<GpuStagingMapStateException>(() => readback.MapForRead(laterTexture!, completion));
                Assert.Equal(GpuStagingMapRefusal.CompletionNotSignaled, pending.Reason);
            }
            else
            {
                Assert.False(laterCompletion.Signaled);
                Assert.Equal(Data, Read(device, stagingBuffer!, completion));
            }
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseBlockingWait);
            await drain;
        }
        AssertValidated(device);
    }

    [NativeFact]
    public void FencedTextureReadMapRefusesUnsignaledFence()
    {
        using var device = Open();
        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var completion = device.Factory.CreateFence();

        var error = Assert.Throws<GpuStagingMapStateException>(() => readback.MapForRead(staging, completion));
        Assert.Equal(GpuStagingMapRefusal.CompletionNotSignaled, error.Reason);
        Assert.Equal(device.Backend, error.Backend);
        Assert.Equal(nameof(IGpuFencedReadback.MapForRead), error.Command);
        _ = device.Map(staging, GpuMapMode.Write);
        device.Unmap(staging);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task TextureRemapReportsBothModesWhileSubmissionOwnsDevice()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var sampled = CreateTexture(device, GpuTextureUsage.Sampled);
        using var completion = device.Factory.CreateFence();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();
        _ = device.Map(staging, GpuMapMode.Write);

        fixture.Invoke(CandidateFixture.Command.HoldSubmit);
        Task submission = Task.Run(() => device.Submit(commands, completion));
        fixture.Invoke(CandidateFixture.Command.AwaitSubmit);
        try
        {
            var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
            var usage = Assert.Throws<GpuStagingMapArgumentException>(() => readback.MapForRead(sampled, completion));
            Assert.Equal(GpuStagingMapRefusal.StagingUsageRequired, usage.Reason);
            Assert.Equal(GpuTextureUsage.Staging, usage.RequiredTextureUsage);
            var error = Assert.Throws<GpuStagingMapStateException>(() => readback.MapForRead(staging, completion));
            Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, error.Reason);
            Assert.Equal(device.Backend, error.Backend);
            Assert.Equal(GpuMapMode.Write, error.ExistingMode);
            Assert.Equal(GpuMapMode.Read, error.RequestedMode);
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseSubmit);
            await submission;
            device.Unmap(staging);
        }
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ALostDeviceRefusesMapsAheadOfUsageAndTakesUploadsQuietly()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var sampled = CreateTexture(device, GpuTextureUsage.Sampled);
        using var completion = device.Factory.CreateFence();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();
        fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        device.Submit(commands);

        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        Action map = () => device.Map(sampled, GpuMapMode.Read);
        Action mapForRead = () => readback.MapForRead(sampled, completion);
        Action unmap = () => device.Unmap(sampled);
        Action emptyUpload = () => device.UpdateTexture(sampled, [], 0, 0, sampled.Width, sampled.Height);
        Assert.All(new[] { map, mapForRead }, call => Assert.Equal(VulkanDeviceMapRefusal.LossLatched,
            Assert.Throws<VulkanDeviceMapException>(call).Reason));
        Assert.Equal(GpuStagingMapRefusal.StagingUsageRequired, Assert.Throws<GpuStagingMapArgumentException>(unmap).Reason);
        Assert.Throws<ArgumentException>(emptyUpload);
        device.UpdateTexture(sampled, [1, 2, 3, 4], 0, 0, sampled.Width, sampled.Height);

        commands.Dispose();
        completion.Dispose();
        sampled.Dispose();
        device.Dispose();
        Assert.All(new[] { map, mapForRead, unmap, emptyUpload }, call => Assert.Throws<ObjectDisposedException>(call));
        Assert.Throws<ObjectDisposedException>(() => device.Map((IGpuTexture)null!, GpuMapMode.Read));
        Assert.Throws<ObjectDisposedException>(() => device.UpdateTexture(null!, [], 0, 0, 1, 1));
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void IdleTextureWriteMapDoesNotDrainUnrelatedWork()
    {
        using var device = Open();
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var unrelated = CreateTexture(device, GpuTextureUsage.Staging);
        using var completion = device.Factory.CreateFence();
        using var commands = device.Factory.CreateCommandList();
        RecordTextureUpload(device, commands, unrelated);
        device.Submit(commands, completion);
        Assert.False(completion.Signaled);

        MappedData mapped = device.Map(staging, GpuMapMode.Write);
        device.Unmap(staging);
        Assert.NotEqual(IntPtr.Zero, mapped.Data);
        Assert.False(completion.Signaled);
        device.WaitForIdle();
        Assert.True(completion.Signaled);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task InUseTextureWriteMapWaitsOnlyForItsLastSubmission()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var unrelated = CreateTexture(device, GpuTextureUsage.Staging);
        using var completion = device.Factory.CreateFence();
        using var later = device.Factory.CreateFence();
        using var commands = device.Factory.CreateCommandList();
        RecordTextureUpload(device, commands, staging);
        device.Submit(commands, completion);
        RecordTextureUpload(device, commands, unrelated);
        device.Submit(commands, later);

        fixture.Invoke(CandidateFixture.Command.ReleaseOnlyWaitedSubmissions);
        fixture.Invoke(CandidateFixture.Command.HoldBlockingWait);
        Task entered = Task.Run(() => fixture.Invoke(CandidateFixture.Command.AwaitBlockingWait));
        Task<MappedData> mapping = Task.Run(() => device.Map(staging, GpuMapMode.Write));
        try
        {
            Assert.Same(entered, await Task.WhenAny(entered, mapping));
            Assert.False(mapping.IsCompleted);
            Assert.False(completion.Signaled);
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseBlockingWait);
            await entered;
            await mapping;
            device.Unmap(staging);
        }
        Assert.True(completion.Signaled);
        Assert.False(later.Signaled);
        device.WaitForIdle();
        Assert.True(later.Signaled);
        AssertValidated(device);
    }

    [NativeFact]
    public void MappedTextureRefusalsBelongToTheCopyAndSubmitOperations()
    {
        using var device = Open();
        using var texture = CreateTexture(device, GpuTextureUsage.Sampled);
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        _ = device.Map(staging, GpuMapMode.Write);
        try
        {
            AssertUsedWhileMapped(device, GpuMapMode.Write, nameof(IGpuCommandList.CopyTexture),
                () => commands.CopyTexture(texture, staging));
            AssertUsedWhileMapped(device, GpuMapMode.Write, nameof(IGpuDevice.UpdateTexture),
                () => device.UpdateTexture(staging, [21, 34, 55, 255], 0, 0, 1, 1));
        }
        finally
        {
            device.Unmap(staging);
        }

        commands.CopyTexture(texture, staging);
        commands.End();
        _ = device.Map(staging, GpuMapMode.Write);
        try
        {
            AssertUsedWhileMapped(device, GpuMapMode.Write, nameof(IGpuDevice.Submit),
                () => device.Submit(commands));
        }
        finally
        {
            device.Unmap(staging);
        }
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }

    [NativeFact]
    public void SamplerFactoryReportsInvalidEnumValues()
    {
        using var device = Open();
        var address = Assert.Throws<ArgumentOutOfRangeException>(() => device.Factory.CreateSampler(new(
            GpuSamplerFilter.MinLinearMagLinearMipLinear, GpuSamplerAddress.Mirror,
            GpuSamplerAddress.Clamp, (GpuSamplerAddress)4)));
        Assert.Equal((GpuSamplerAddress)4, address.ActualValue);
        var filter = Assert.Throws<ArgumentOutOfRangeException>(() => device.Factory.CreateSampler(new(
            (GpuSamplerFilter)5, GpuSamplerAddress.Mirror, GpuSamplerAddress.Clamp, GpuSamplerAddress.Border)));
        Assert.Equal((GpuSamplerFilter)5, filter.ActualValue);
        using var sampler = device.Factory.CreateSampler(new(GpuSamplerFilter.MinLinearMagLinearMipLinear,
            GpuSamplerAddress.Mirror, GpuSamplerAddress.Clamp, GpuSamplerAddress.Border));
        AssertValidated(device);
    }

    static IGpuTexture CreateTexture(IGpuDevice device, GpuTextureUsage usage)
        => device.Factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, usage));

    static void RecordTextureUpload(IGpuDevice device, IGpuCommandList commands, IGpuTexture staging)
    {
        using var source = CreateTexture(device, GpuTextureUsage.Sampled);
        device.UpdateTexture(source, [21, 34, 55, 255], 0, 0, 1, 1);
        commands.Begin();
        commands.CopyTexture(source, staging);
        commands.End();
    }

    static byte ReadTexture(IGpuDevice device, IGpuTexture staging, MappedData map)
    {
        try
        {
            return Marshal.ReadByte(map.Data);
        }
        finally
        {
            device.Unmap(staging);
        }
    }
}
