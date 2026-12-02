using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void ComputeCapabilityMatchesTheManagedVulkanDevice()
    {
        using var candidate = Open();
        using var control = new VulkanBackendProvider().CreateHeadless().Device;

        Assert.True(control.Capabilities.SupportsCompute);
        Assert.Equal(control.Capabilities.SupportsCompute, candidate.Capabilities.SupportsCompute);
        AssertValidated(candidate);
    }

    [NativeFact]
    public void ComputeDispatchRequiresRecordingAndABoundPipeline()
    {
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        var outside = Assert.Throws<GpuRecordingStateException>(() => commands.Dispatch(2, 3, 4));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, outside.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, outside.Backend);
        Assert.Equal("Dispatching compute", outside.Command);

        commands.Begin();
        var missing = Assert.Throws<GpuRecordingStateException>(() => commands.Dispatch(2, 3, 4));
        Assert.Equal(GpuRecordingStateRefusal.ComputePipelineNotBound, missing.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, missing.Backend);
        Assert.Equal(nameof(IGpuCommandList.Dispatch), missing.Command);
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void ComputePipelineBindPreservesReleasedPipelineIdentifiers()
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
    public void ComputeBindReportsTheSlotAndCallerOffset()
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

        commands.SetComputeResourceSet(3, set);
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void ComputePipelineChecksBindingsBeforeNativeDispatch()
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
    [Theory]
    [InlineData(0u, "groupCountX", 33u)]
    [InlineData(1u, "groupCountY", 17u)]
    [InlineData(2u, "groupCountZ", 9u)]
    public void DispatchLimitKeepsTheRejectedAxisAndCount(uint axis, string parameter, uint count)
    {
        var native = new khaoz_gpu_refusal
        {
            reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT,
            binding = axis,
            invalid_value = count,
        };
        var failure = Assert.IsType<ArgumentOutOfRangeException>(NativeGpuRecordingRefusal.Translate(
            in native, GpuBackendKind.VulkanNative, nameof(IGpuCommandList.Dispatch), "Dispatch group count"));
        Assert.Equal(parameter, failure.ParamName);
        Assert.Equal(count, failure.ActualValue);
    }

    [Theory]
    [InlineData(GpuBackendKind.VulkanNative, false)]
    [InlineData(GpuBackendKind.VulkanNative, true)]
    [InlineData(GpuBackendKind.MetalNative, false)]
    [InlineData(GpuBackendKind.MetalNative, true)]
    public void DynamicBindingRefusalKeepsDrawDiagnostics(GpuBackendKind backend, bool outside)
    {
        bool metal = backend == GpuBackendKind.MetalNative;
        uint rangeBytes = outside ? 256u : 32u;
        var native = new khaoz_gpu_refusal
        {
            reason = (uint)(outside
                ? khaoz_gpu_reason.KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE
                : khaoz_gpu_reason.KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT),
            binding = 2,
            shader_stage = 3,
            limit = 16,
            dynamic_offset = new()
            {
                ring_base = metal ? 512ul : 0ul,
                range_offset = 16,
                caller_offset = 3,
                range_bytes = rangeBytes,
                segment_stride = 256,
            },
        };

        var failure = Assert.IsType<GpuDynamicBindingRangeException>(NativeGpuRecordingRefusal.Translate(
            in native, backend, nameof(IGpuCommandList.Draw), "Dynamic buffer offset"));
        Assert.Equal(outside ? GpuDynamicBindingRefusal.WindowOutsideSegment : GpuDynamicBindingRefusal.OffsetMisaligned,
            failure.Reason);
        Assert.Equal(outside ? "range" : metal ? "dynamicOffset" : "dynamicUniform", failure.ParamName);
        if (outside && metal) Assert.Equal(rangeBytes, failure.ActualValue);
        else if (outside) Assert.Equal((ulong)rangeBytes, failure.ActualValue);
        else if (metal) Assert.Equal(3u, failure.ActualValue);
        else Assert.Equal(19ul, failure.ActualValue);

        Assert.Equal(outside || metal ? null : 2u, failure.Set);
        Assert.Equal(outside || metal ? null : 3u, failure.Binding);
        Assert.Equal(outside ? null : metal ? 531ul : 19ul, failure.ComposedOffset);
        Assert.Equal(outside ? null : 16ul, failure.AlignmentBytes);
        Assert.Equal(outside ? null : metal ? 512ul : 0ul, failure.RingBase);
        Assert.Equal(16ul, failure.RangeOffset);
        Assert.Equal(3ul, failure.DynamicOffset);
        Assert.Equal((ulong)rangeBytes, failure.RangeBytes);
        Assert.Equal(256ul, failure.SegmentStride);
        Assert.Equal(outside && metal ? "GpuBufferRange" : null, failure.RecoveryOperation);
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
