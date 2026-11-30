using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

[CollectionDefinition("Vulkan candidate", DisableParallelization = true)]
public sealed class CandidateCollection;

[Collection("Vulkan candidate")]
public sealed partial class CandidateTests
{
    const uint BufferSize = 16;
    const uint Data = 0x1fe2d3c4;

    [NativeFact]
    public void HeadlessCreationUsesTheCandidate()
    {
        using var device = Open(out var threading);
        Assert.Equal(GpuBackendKind.VulkanNative, device.Backend);
        Assert.NotEmpty(device.Capabilities.DeviceName);
        Assert.True(device.Capabilities.SupportsCompletionFences);
        Assert.False(device.Capabilities.SupportsTimestamps);
        Assert.Equal(new GpuThreadingCaps(true, false), threading);
        Assert.False(device.Capabilities.SupportsCompute);
        Assert.False(device.Capabilities.SupportsShadowMaps);
        if (Environment.GetEnvironmentVariable("KE_VULKAN_DEVICE") == "llvmpipe")
            Assert.True(device.Diagnostics.SoftwareAdapter);
        AssertValidated(device);
    }

    [NativeFact]
    public void BufferUploadAndReadbackUseTheCompletionFence()
    {
        using var device = Open();
        using var source = device.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        using var also = device.Factory.CreateFence();

        device.UpdateBuffer(source, 4, Data);
        commands.Begin();
        commands.CopyBuffer(source, 4, target, 8, sizeof(uint));
        commands.End();
        device.Submit(commands, new IGpuFence[] { fence, also });
        device.WaitForIdle();
        Assert.True(fence.Signaled);
        Assert.True(also.Signaled);
        Assert.Equal(Data, Read(device, target, fence, 8));
        fence.Reset();
        Assert.False(fence.Signaled);
        AssertValidated(device);
    }

    [NativeFact]
    public void CopyRejectsAResourceOwnedByAnotherCandidateDevice()
    {
        using var device = Open();
        using var other = Open();
        using var source = device.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
        using var foreign = other.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var error = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => commands.CopyBuffer(foreign, 0, target, 0, sizeof(uint)));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, error.Reason);
        Assert.Equal("src", error.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, error.ExpectedBackend);
        Assert.Equal(Assert.IsType<CppGpuBuffer>(foreign).Handle, error.ResourceHandle);
        Assert.Equal(Assert.IsType<CppGpuDevice>(device).Handle, error.ExpectedOwner);
        Assert.Equal(Assert.IsType<CppGpuDevice>(other).Handle, error.ActualOwner);

        commands.CopyBuffer(source, 0, target, 0, sizeof(uint));
        commands.End();
        AssertValidated(device);
        AssertValidated(other);
    }

    [NativeFact]
    public void RecordedResourcesSurviveWrapperDisposal()
    {
        using var device = Open();
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        RecordTransfer(device, target, commands);
        device.Submit(commands, fence);
        commands.Dispose();
        device.WaitForIdle();
        Assert.Equal(Data, Read(device, target, fence));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void InconclusiveWaitPreservesWorkForTheNextDrain()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var target = Staging(device);
        using var fence = device.Factory.CreateFence();
        using (var commands = device.Factory.CreateCommandList())
        {
            RecordTransfer(device, target, commands, fixture);
            device.Submit(commands, fence);
        }

        Assert.False(Assert.IsType<CppGpuDevice>(device).TryWaitForIdle(0));
        Span<byte> unready = stackalloc byte[sizeof(uint)];
        unready.Fill(0x68);
        Assert.False(device.TryReadBuffer(target, fence, 0, unready));
        Assert.Equal(0x68686868u, MemoryMarshal.Read<uint>(unready));

        Assert.Equal(1u, fixture.TransferSourceState());
        device.WaitForIdle();
        Assert.Equal(2u, fixture.TransferSourceState());
        Assert.Equal(Data, Read(device, target, fence));
        AssertValidated(device);
    }

    [NativeFact]
    public void UnsupportedFeatureRefusesWithTheFeatureName()
    {
        using var device = Open();
        var error = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateComputeShaderFromSpirv(string.Empty));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, error.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateComputeShaderFromSpirv), error.FeatureName);
        using var supported = device.Factory.CreateFence();
        Assert.False(supported.Signaled);
        AssertValidated(device);
    }

    static IGpuDevice Open() => Open(out _);

    static IGpuDevice Open(out GpuThreadingCaps? threading)
    {
        IGpuBackendProvider provider = KhaozEngineVulkan.CreateCandidate();
        Assert.IsType<CppVulkanProvider>(provider);
        GpuBackendProviders.Register(GpuBackendKind.VulkanNative, provider);
        var creation = GpuBackendProviders.Require(GpuBackendKind.VulkanNative).CreateHeadless();
        threading = creation.ThreadingCaps;
        return creation.Device;
    }

    static IGpuBuffer Staging(IGpuDevice device) => device.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.Staging));

    static void RecordTransfer(IGpuDevice device, IGpuBuffer target, IGpuCommandList commands,
        CandidateFixture? fixture = null)
    {
        using var source = device.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
        commands.Begin();
        commands.UpdateBuffer(source, 0, Data);
        fixture?.Invoke(CandidateFixture.Command.ObserveTransferSource);
        commands.CopyBuffer(source, 0, target, 0, sizeof(uint));
        commands.End();
    }

    static uint Read(IGpuDevice device, IGpuBuffer buffer, IGpuFence completion, uint offset = 0)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        Assert.True(device.TryReadBuffer(buffer, completion, offset, bytes));
        return MemoryMarshal.Read<uint>(bytes);
    }

    static void AssertValidated(IGpuDevice device)
    {
        var validation = Assert.IsType<CppGpuDevice>(device).ValidationState;
        Assert.True(validation.Armed);
        if (validation.Errors != 0)
        {
            Assert.Fail($"{validation.Errors} validation error(s). Recent warning and error lines:{Environment.NewLine}"
                + string.Join(Environment.NewLine, CandidateValidationLog.RecentLines));
        }
    }
}
