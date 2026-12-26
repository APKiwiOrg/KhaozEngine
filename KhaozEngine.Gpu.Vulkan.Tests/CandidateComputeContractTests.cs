using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ComputePipelineReportsTheDynamicUniformLimit()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.LimitComputeDynamicUniforms);
        using var device = Open();
        var factory = device.Factory;
        var first = new GpuShaderBinding("First", 0, 0, GpuResourceKind.UniformBuffer, 0, 0);
        var second = new GpuShaderBinding("Second", 1, 0, GpuResourceKind.UniformBuffer, 1, 1);
        using var layout = factory.CreateResourceLayout(new(new GpuResourceLayoutElement("Uniform",
            GpuResourceKind.UniformBuffer, GpuShaderStages.Compute)));
        using var accepted = factory.CreateComputeShader(EmptyComputeProgram("accepted", first));
        using var control = factory.CreateComputePipeline(new(accepted, layout));
        using var rejected = factory.CreateComputeShader(EmptyComputeProgram("rejected", first, second));
        var failure = Assert.Throws<VulkanDescriptorLimitException>(() => factory.CreateComputePipeline(new(rejected, layout, layout)));
        Assert.Equal(VulkanDescriptorLimitRefusal.DynamicUniformLimitExceeded, failure.Reason);
        Assert.Equal("maxDescriptorSetUniformBuffersDynamic", failure.LimitName);
        Assert.Equal(2, failure.RequestedCount);
        Assert.Equal(1u, failure.Limit);
        Assert.Equal(2, failure.SetLayoutCount);
        AssertValidated(device);
    }

    static GpuComputeProgram EmptyComputeProgram(string label, params GpuShaderBinding[] bindings)
    {
        uint[] emptyCompute =
        [
            0x07230203, 0x00010000, 0, 5, 0, 0x00020011, 1, 0x0003000e, 0, 1,
            0x0005000f, 5, 1, 0x6e69616d, 0, 0x00060010, 1, 17, 1, 1, 1, 0x00020013, 2,
            0x00030021, 3, 2, 0x00050036, 2, 1, 0, 3, 0x000200f8, 4, 0x000100fd, 0x00010038,
        ];
        var stage = new GpuShaderStageCode("main", System.Runtime.InteropServices.MemoryMarshal.AsBytes(emptyCompute.AsSpan()).ToArray(), "", "");
        return new GpuComputeProgram(label, "", stage, bindings, 1, 1, 1);
    }

    [NativeFact]
    public void ComputeUniformRotationUsesFrozenFrameDepth()
    {
        var provider = new CppVulkanProvider();
        string? previous = Environment.GetEnvironmentVariable(VulkanFramesInFlight.EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(VulkanFramesInFlight.EnvVarName, "2");
            var settings = provider.ResolveHeadlessSettings(new GpuPipelineDiagnosticRequest(false, false));
            Environment.SetEnvironmentVariable(VulkanFramesInFlight.EnvVarName, "3");
            using var device = provider.CreateHeadless(settings).Device;
            var factory = device.Factory;
            using var buffer = factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
            using var layout = factory.CreateResourceLayout(new(new GpuResourceLayoutElement("Uniform",
                GpuResourceKind.UniformBuffer, GpuShaderStages.Compute, dynamic: true)));
            using var set = factory.CreateResourceSet(new(layout, new GpuBufferRange(buffer, 0, 16)));
            using var shader = factory.CreateComputeShader(EmptyComputeProgram("uniform",
                new GpuShaderBinding("Uniform", 0, 0, GpuResourceKind.UniformBuffer, 0, 0)));
            using var pipeline = factory.CreateComputePipeline(new(shader, layout));
            using var commands = factory.CreateCommandList();

            for (uint frame = 0; frame < 2; frame++)
            {
                commands.Begin();
                commands.UpdateBuffer(buffer, 0, frame);
                commands.End();
                device.Submit(commands);
            }

            commands.Begin();
            commands.UpdateBuffer(buffer, 0, 2u);
            commands.SetComputePipeline(pipeline);
            commands.SetComputeResourceSet(0, set, 1);
            var alignment = Assert.Throws<GpuDynamicBindingRangeException>(() => commands.Dispatch(1, 1, 1));
            Assert.Equal(GpuDynamicBindingRefusal.OffsetMisaligned, alignment.Reason);
            Assert.Equal(0ul, alignment.RingBase);
            commands.SetComputeResourceSet(0, set);
            commands.Dispatch(1, 1, 1);
            commands.End();
            device.Submit(commands);
            device.WaitForIdle();
            AssertValidated(device);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VulkanFramesInFlight.EnvVarName, previous);
        }
    }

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
        using var pipeline = new CppGpuComputePipeline((CppGpuDevice)device, 0, VulkanPipelineDiagnostics.DisabledIdentity);
        var outside = Assert.Throws<GpuRecordingStateException>(() => commands.SetComputePipeline(pipeline));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, outside.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, outside.Backend);
        Assert.Equal("Binding a compute pipeline", outside.Command);
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording,
            Assert.Throws<GpuRecordingStateException>(() => commands.SetComputePipeline(null!)).Reason);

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
        var identity = VulkanShaderIdentity.CandidateProgram(program, program.Compute.Spirv.Span);
        using var shader = new CppGpuComputeShader((CppGpuDevice)device, 0, program, identity);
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
    [Theory, Trait("Category", "Native")]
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

    [Theory, Trait("Category", "Native")]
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

    [Fact, Trait("Category", "Native")]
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
