using System;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PinnedAdapterResolvesCompletedFrameTimestamps(bool candidate)
    {
        var control = new VulkanBackendProvider();
        var settings = control.ResolveHeadlessSettings(new(false, false));
        using var selected = control.CreateHeadless(settings).Device;
        var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(selected).DiagnosticConfiguration;
        IGpuHeadlessDiagnosticProvider provider = candidate
            ? Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate())
            : control;

        using var device = provider.CreateHeadless(settings.WithAdapter(configuration.AdapterKey)).Device;
        using var pool = device.Factory.CreateTimestampPool(3);
        using var fence = device.Factory.CreateFence();
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.BeginTimestamps(pool, 3);
        commands.WriteTimestamp(pool, 0);
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.Black);
        commands.WriteTimestamp(pool, 1);
        commands.ClearColorTarget(0, Color.White);
        Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(pool, 2);
        commands.End();

        ulong[] ticks = [37, 41, 43, 47];
        Assert.Equal(GpuTimestampStatus.Pending, pool.TryResolve(fence, ticks, out double period));
        Assert.Equal(0d, period);
        Assert.Equal(new ulong[] { 37, 41, 43, 47 }, ticks);
        device.Submit(commands, fence);
        device.WaitForIdle();
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, ticks, out period));
        Assert.Equal(0ul, ticks[0]);
        Assert.True(ticks[2] >= ticks[1]);
        Assert.Equal(47ul, ticks[3]);
        Assert.True(double.IsFinite(period) && period > 0d);
        ulong[] repeated = [0, 0, 0, 47];
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, repeated, out double repeatedPeriod));
        Assert.Equal(ticks, repeated);
        Assert.Equal(period, repeatedPeriod);
        if (candidate)
            AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(nameof(IGpuResourceFactory.CreateTimestampPool))]
    [InlineData(nameof(IGpuCommandList.BeginTimestamps))]
    [InlineData(nameof(IGpuCommandList.WriteTimestamp))]
    [InlineData(nameof(IGpuCommandList.EndTimestamps))]
    [InlineData(nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd))]
    public void TimestampRefusalIdentifiesTheOperationAndBackend(string operation)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DisableTimestamps);
        using var device = Open();
        Assert.False(device.Capabilities.SupportsTimestamps);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        Action query = operation switch
        {
            nameof(IGpuResourceFactory.CreateTimestampPool) => () => device.Factory.CreateTimestampPool(1),
            nameof(IGpuCommandList.BeginTimestamps) => () => commands.BeginTimestamps(null!, 1),
            nameof(IGpuCommandList.WriteTimestamp) => () => commands.WriteTimestamp(null!, 0),
            nameof(IGpuCommandList.EndTimestamps) => () => commands.EndTimestamps(null!),
            nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd) => () =>
                Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(null!, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown timestamp operation."),
        };
        var refusal = Assert.Throws<GpuTimestampUnsupportedException>(query);
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(operation, refusal.Command);
        commands.End();
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void UnsupportedTimestampQueueRefusesBeforePoolOwnership()
    {
        using var fixture = new CandidateFixture();
        using var other = Open();
        using var pool = other.Factory.CreateTimestampPool(1);
        fixture.Invoke(CandidateFixture.Command.DisableTimestamps);
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var refusal = Assert.Throws<GpuTimestampUnsupportedException>(() => commands.BeginTimestamps(pool, 1));
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(nameof(IGpuCommandList.BeginTimestamps), refusal.Command);
        commands.End();
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void FinishedTailReportsTimestampDeviceLossWithoutPublishingTicks()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var pool = device.Factory.CreateTimestampPool(1);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        commands.Begin();
        commands.BeginTimestamps(pool, 1);
        Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(pool, 0);
        commands.End();
        fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        var loss = Assert.Throws<VulkanResultException>(() => device.Submit(commands, fence));
        Assert.Equal(VulkanResultRefusal.CandidateDeviceLost, loss.Reason);

        ulong[] ticks = [37];
        var refusal = Assert.Throws<GpuTimestampStateException>(() => pool.TryResolve(fence, ticks, out _));
        Assert.Equal(GpuTimestampRefusal.TimestampDeviceUnavailable, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(37ul, ticks[0]);
        AssertValidated(device);
    }

    [NativeFact]
    public void PipelineDiagnosticRefusalIdentifiesTheRead()
    {
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        var read = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline);
        var refusal = Assert.Throws<VulkanFeatureException>(() => read.ReadCompilerReport());
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(nameof(IGpuPipelineDiagnostics.ReadCompilerReport), refusal.FeatureName);
        Assert.Equal(device.Capabilities.DeviceName, refusal.DeviceName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, refusal.DiagnosticReason);
        Assert.Equal(Assert.IsType<CppGpuPipeline>(pipeline).Handle, refusal.PipelineHandle);
    }

    [NativeFact]
    public void PipelineConstructionWitnessSurvivesDisposalWithoutCapture()
    {
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        var construction = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline);
        pipeline.Dispose();

        var witness = construction.ConstructionIdentity;
        Assert.Same(witness, construction.ConstructionIdentity);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.PipelineSha256.Status);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.ShaderArtifactSha256.Status);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.LayoutSha256.Status);
    }

    [Theory]
    [InlineData(GpuDiagnosticStatus.Unsupported, GpuDiagnosticAvailabilityReason.NotRequested)]
    [InlineData(GpuDiagnosticStatus.Invalid, GpuDiagnosticAvailabilityReason.QueryFailed)]
    public void PipelineCompilerReportPreservesNativeAvailability(GpuDiagnosticStatus status, GpuDiagnosticAvailabilityReason reason)
    {
        var witness = KhaozEngine.Gpu.Vulkan.Internal.VulkanPipelineDiagnostics.DisabledIdentity;
        var native = new khaoz_gpu_diagnostic_read_result { status = (uint)status, reason = (uint)reason };
        var report = CppGpuPipeline.MaterializeCompilerReport(witness, in native, []);
        Assert.Same(witness, report.Identity);
        Assert.Equal(status, report.Status);
        Assert.Empty(report.Executables);
    }

    [Fact]
    public void AvailablePipelineCompilerReportKeepsTheNativeIdentity()
    {
        var construction = KhaozEngine.Gpu.Vulkan.Internal.VulkanPipelineDiagnostics.DisabledIdentity;
        var captured = construction with
        {
            PipelineSha256 = new(new string('a', 64), "test-pipeline/1", GpuDiagnosticStatus.Available, null),
            DiagnosticConfigurationSha256 = new(new string('b', 64), "test-capture/1", GpuDiagnosticStatus.Available, null),
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(new GpuPipelineCompilerReport(
            captured, GpuDiagnosticStatus.Available, null, []));
        var native = new khaoz_gpu_diagnostic_read_result
        {
            status = (uint)GpuDiagnosticStatus.Available,
            written_bytes = (uint)payload.Length,
        };

        var report = CppGpuPipeline.MaterializeCompilerReport(construction, in native, payload);
        Assert.Equal(GpuDiagnosticStatus.Available, report.Status);
        Assert.Equal(captured.PipelineSha256, report.Identity.PipelineSha256);
        Assert.Equal(captured.DiagnosticConfigurationSha256, report.Identity.DiagnosticConfigurationSha256);
    }

    [Fact]
    public void TimestampLossRefusalUsesTheTimestampFamily()
    {
        var native = new khaoz_gpu_refusal { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DEVICE_LOST };
        var refusal = Assert.IsType<GpuTimestampStateException>(NativeGpuTimestampRefusal.Translate(in native,
            GpuBackendKind.VulkanNative, nameof(IGpuTimestampPool.TryResolve), "Device unavailable", "completion"));
        Assert.Equal(GpuTimestampRefusal.TimestampDeviceUnavailable, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
    }

    [NativeFact]
    public void ForeignCandidateTimestampPoolIdentifiesItsOwnerAndType()
    {
        using var device = Assert.IsType<CppGpuDevice>(Open());
        using var other = Assert.IsType<CppGpuDevice>(Open());
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        using var foreign = Assert.IsType<CppGpuTimestampPool>(other.Factory.CreateTimestampPool(1));
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => commands.BeginTimestamps(foreign, 1));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, refusal.Reason);
        Assert.Equal("pool", refusal.ParamName);
        Assert.Equal(typeof(CppGpuTimestampPool), refusal.ActualType);
        Assert.Equal(typeof(CppGpuTimestampPool), refusal.ExpectedType);
        Assert.Equal(foreign.Handle, refusal.ResourceHandle);
        Assert.Equal(device.Handle, refusal.ExpectedOwner);
        Assert.Equal(other.Handle, refusal.ActualOwner);
        commands.End();
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenDiagnosticRefusalIdentifiesTheRequestedFeature(bool runtimeInvocations)
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate());
        var request = new GpuPipelineDiagnosticRequest(!runtimeInvocations, runtimeInvocations);
        var baseline = provider.ResolveHeadlessSettings(new(false, false));
        var fromResolve = Assert.Throws<VulkanFeatureException>(() => provider.ResolveHeadlessSettings(request));
        var frozen = baseline.WithDiagnostics(request);
        var fromOpen = Assert.Throws<VulkanFeatureException>(() => provider.CreateHeadless(frozen));
        string feature = runtimeInvocations ? nameof(GpuPipelineDiagnosticRequest.RuntimeInvocations)
            : nameof(GpuPipelineDiagnosticRequest.CompilerMetadata);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, fromResolve.Reason);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, fromOpen.Reason);
        Assert.Equal(feature, fromResolve.FeatureName);
        Assert.Equal(feature, fromOpen.FeatureName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, fromResolve.DiagnosticReason);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, fromOpen.DiagnosticReason);
        Assert.Equal(request, fromResolve.DiagnosticRequest);
        Assert.Equal(request, fromOpen.DiagnosticRequest);
    }
}
