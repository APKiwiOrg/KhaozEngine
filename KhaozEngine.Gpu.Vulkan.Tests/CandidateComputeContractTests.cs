using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void DormantComputeDispatchPreservesRecordingRefusal()
    {
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        var outside = Assert.Throws<GpuRecordingStateException>(() => commands.Dispatch(2, 3, 4));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, outside.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, outside.Backend);
        Assert.Equal("Dispatching compute", outside.Command);

        commands.Begin();
        var unavailable = Assert.Throws<VulkanFeatureException>(() => commands.Dispatch(2, 3, 4));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, unavailable.Reason);
        Assert.Equal(nameof(IGpuCommandList.Dispatch), unavailable.FeatureName);
        commands.End();
        Assert.False(device.Capabilities.SupportsCompute);
        AssertValidated(device);
    }

    [NativeFact]
    public void DormantComputePipelineBindPreservesReleasedPipelineIdentifiers()
    {
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        using var pipeline = new CppGpuComputePipeline((CppGpuDevice)device, 0);
        var outside = Assert.Throws<GpuRecordingStateException>(() => commands.SetComputePipeline(pipeline));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, outside.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, outside.Backend);
        Assert.Equal("Binding a compute pipeline", outside.Command);

        commands.Begin();
        var released = Assert.Throws<GpuResourceOwnershipDisposedException>(() => commands.SetComputePipeline(pipeline));
        Assert.Equal(GpuResourceOwnershipRefusal.NativeHandleReleased, released.Reason);
        Assert.Equal("VkPipeline", released.NativeHandleKind);
        Assert.Equal("compute pipeline", released.ResourceKind);
        Assert.Equal("binding compute pipeline", released.Context);
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void DormantComputeBindReportsTheSlotAndCallerOffset()
    {
        using var device = Open();
        var factory = device.Factory;
        using var buffer = factory.CreateBuffer(new(64, GpuBufferUsage.UniformBuffer));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Constants", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)));
        using var set = factory.CreateResourceSet(new(layout, buffer));
        using var commands = factory.CreateCommandList();
        commands.Begin();
        var offset = Assert.Throws<GpuDynamicBindingException>(() => commands.SetComputeResourceSet(3, set, 256));
        Assert.Equal(GpuDynamicBindingRefusal.DynamicElementMissing, offset.Reason);
        Assert.Equal("dynamicOffset", offset.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, offset.Backend);
        Assert.Equal(3u, offset.Set);
        Assert.Equal(256u, offset.DynamicOffset);

        var unavailable = Assert.Throws<VulkanFeatureException>(() => commands.SetComputeResourceSet(3, set));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, unavailable.Reason);
        Assert.Equal(nameof(IGpuCommandList.SetComputeResourceSet), unavailable.FeatureName);
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void DormantComputePipelineChecksBindingsBeforeNativeDispatch()
    {
        using var device = Open();
        var program = new GpuComputeProgram("compute-layout-mismatch", "", LoadCompiledProgram().Fragment,
            [new("Constants", 2, 3, GpuResourceKind.UniformBuffer, 0, 0)], 1, 1, 1);
        using var shader = new CppGpuComputeShader((CppGpuDevice)device, 0, program);
        var failure = Assert.Throws<ShaderValidationException>(() => device.Factory.CreateComputePipeline(new(shader)));
        Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, failure.Reason);
        Assert.Equal(program.Id, failure.Label);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.Equal(2, failure.Set);
        Assert.Equal(3, failure.Binding);
        AssertValidated(device);
    }
}

public sealed class SharedComputeRecordingRefusalTests
{
    [Fact]
    public void DispatchLimitKeepsTheRejectedAxisAndCount()
    {
        var native = new khaoz_gpu_refusal
        {
            reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT,
            binding = 1,
            invalid_value = 17,
        };
        var failure = Assert.IsType<ArgumentOutOfRangeException>(NativeGpuRecordingRefusal.Translate(
            in native, GpuBackendKind.VulkanNative, nameof(IGpuCommandList.Dispatch), "Dispatch group count"));
        Assert.Equal("groupCountY", failure.ParamName);
        Assert.Equal(17u, failure.ActualValue);
    }

    [Fact]
    public void MissingComputePipelineKeepsBackendAndCommand()
    {
        var native = new khaoz_gpu_refusal
        {
            reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND,
        };
        var failure = Assert.IsType<GpuRecordingStateException>(NativeGpuRecordingRefusal.Translate(
            in native, GpuBackendKind.MetalNative, nameof(IGpuCommandList.Dispatch), "Compute pipeline"));
        Assert.Equal(GpuRecordingStateRefusal.ComputePipelineNotBound, failure.Reason);
        Assert.Equal(GpuBackendKind.MetalNative, failure.Backend);
        Assert.Equal(nameof(IGpuCommandList.Dispatch), failure.Command);
    }
}
