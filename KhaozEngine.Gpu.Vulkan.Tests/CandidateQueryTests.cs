using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(nameof(IGpuResourceFactory.CreateTimestampPool))]
    [InlineData(nameof(IGpuCommandList.BeginTimestamps))]
    [InlineData(nameof(IGpuCommandList.WriteTimestamp))]
    [InlineData(nameof(IGpuCommandList.EndTimestamps))]
    [InlineData(nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd))]
    public void TimestampRefusalIdentifiesTheOperationAndBackend(string operation)
    {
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

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PipelineDiagnosticRefusalIdentifiesTheRead(bool identity)
    {
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        Action read = identity
            ? () => _ = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity
            : () => Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline).ReadCompilerReport();
        var refusal = Assert.Throws<VulkanFeatureException>(read);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(identity ? nameof(IGpuPipelineConstructionDiagnostics.ConstructionIdentity)
            : nameof(IGpuPipelineDiagnostics.ReadCompilerReport), refusal.FeatureName);
        Assert.Equal(device.Capabilities.DeviceName, refusal.DeviceName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, refusal.DiagnosticReason);
        Assert.Equal(Assert.IsType<KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuPipeline>(pipeline).Handle, refusal.PipelineHandle);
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
