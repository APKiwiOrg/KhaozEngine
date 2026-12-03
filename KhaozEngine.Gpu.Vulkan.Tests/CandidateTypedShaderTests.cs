using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_metal_namespace;
using static KhaozEngine.Native.Interop.khaoz_gpu_resource_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_stage;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(GpuShaderStages.Vertex, 0)]
    [InlineData(GpuShaderStages.Fragment, (int)KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES + 1)]
    public void TypedGraphicsReportsInvalidEntryOnItsStage(GpuShaderStages stage, int entryLength)
    {
        using var device = Open();
        ulong owner = Assert.IsType<CppGpuDevice>(device).Handle;
        byte[] invalidEntry = new byte[entryLength];
        Array.Fill(invalidEntry, (byte)'x');
        var vertex = new NativeGpuShader.StageCode("vertex void position() {}"u8,
            stage == GpuShaderStages.Vertex ? invalidEntry : "position"u8, true);
        var fragment = new NativeGpuShader.StageCode("fragment void color() {}"u8,
            stage == GpuShaderStages.Fragment ? invalidEntry : "color"u8, false);

        var (status, _, refusal) = NativeGpuShader.CreateGraphics(owner, KHAOZ_GPU_SHADER_PAYLOAD_MSL, vertex, fragment, []);
        var failure = Assert.Throws<ShaderValidationArgumentException>(() => CppGpuCall.Check(status, in refusal, "graphics program"));

        Assert.Equal(ShaderValidationRefusal.ShaderEntryPointInvalid, failure.Reason);
        Assert.Equal(stage, failure.Stage);
        Assert.Equal(entryLength, failure.ByteLength);
        AssertValidated(device);
    }

    [NativeFact]
    public void WellFormedTypedGraphicsReachesCandidateRefusal()
    {
        using var device = Open();
        ulong owner = Assert.IsType<CppGpuDevice>(device).Handle;
        var vertex = new NativeGpuShader.StageCode("vertex void position() {}"u8, "position"u8, true);
        var fragment = new NativeGpuShader.StageCode("fragment void color() {}"u8, "color"u8, false);
        var binding = NativeGpuShader.Binding(2, 4, KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE, (uint)KHAOZ_GPU_SHADER_FRAGMENT, 3);

        var (status, handle, refusal) = NativeGpuShader.CreateGraphics(owner, KHAOZ_GPU_SHADER_PAYLOAD_MSL, vertex, fragment, [binding]);

        Assert.True(NativeGpuApi.IsUnsupported(status, in refusal));
        Assert.Equal(0ul, handle);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(ShaderValidationRefusal.ProgramStageMismatch)]
    [InlineData(ShaderValidationRefusal.ShaderPrecisionFlagInvalid)]
    [InlineData(ShaderValidationRefusal.ShaderPayloadKindsMismatch)]
    public unsafe void TypedGraphicsReportsStageRecordIdentifiers(ShaderValidationRefusal reason)
    {
        using var device = Open();
        ulong owner = Assert.IsType<CppGpuDevice>(device).Handle;
        ReadOnlySpan<byte> vertexSource = "vertex void position() {}"u8;
        ReadOnlySpan<byte> fragmentSource = "fragment void color() {}"u8;
        ReadOnlySpan<byte> fragmentSpirv = LoadCompiledProgram().Fragment.Spirv.Span;
        ReadOnlySpan<byte> vertexEntry = "position"u8;
        ReadOnlySpan<byte> fragmentEntry = "color"u8;
        bool mixedKinds = reason == ShaderValidationRefusal.ShaderPayloadKindsMismatch;
        ReadOnlySpan<byte> fragmentBytes = mixedKinds ? fragmentSpirv : fragmentSource;
        var fragmentKind = mixedKinds ? KHAOZ_GPU_SHADER_PAYLOAD_SPIRV : KHAOZ_GPU_SHADER_PAYLOAD_MSL;
        var fragmentStage = reason == ShaderValidationRefusal.ProgramStageMismatch
            ? KHAOZ_GPU_SHADER_COMPUTE : KHAOZ_GPU_SHADER_FRAGMENT;
        const uint invalidPrecision = 42;
        khaoz_gpu_refusal refusal;
        ulong handle = 0;
        int status;
        fixed (byte* vertexData = vertexSource, vertexName = vertexEntry,
            fragmentData = fragmentBytes, fragmentName = fragmentEntry)
        {
            var vertex = NativeGpuShader.Payload(KHAOZ_GPU_SHADER_VERTEX, KHAOZ_GPU_SHADER_PAYLOAD_MSL,
                vertexData, (uint)vertexSource.Length, vertexName, (uint)vertexEntry.Length, false);
            var fragment = NativeGpuShader.Payload(fragmentStage, fragmentKind,
                fragmentData, (uint)fragmentBytes.Length, fragmentName, (uint)fragmentEntry.Length, false);
            if (reason == ShaderValidationRefusal.ShaderPrecisionFlagInvalid)
                fragment.precise_math = invalidPrecision;
            var description = new khaoz_gpu_graphics_program_desc
            {
                size = (uint)sizeof(khaoz_gpu_graphics_program_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                vertex = &vertex,
                fragment = &fragment,
            };
            status = khaoz_gpu_graphics_program_create(owner, &description, &handle, &refusal);
        }

        var details = refusal;
        var failure = Assert.Throws<ShaderValidationArgumentException>(() => CppGpuCall.Check(status, in details, "graphics program"));

        Assert.Equal(reason, failure.Reason);
        Assert.Equal((GpuShaderStages)fragmentStage, failure.Stage);
        Assert.Equal(reason == ShaderValidationRefusal.ProgramStageMismatch ? GpuShaderStages.Fragment : null, failure.ExpectedStage);
        Assert.Equal(mixedKinds ? (uint)KHAOZ_GPU_SHADER_PAYLOAD_MSL : null, failure.ExpectedPayloadKind);
        Assert.Equal(mixedKinds ? (uint)fragmentKind : reason == ShaderValidationRefusal.ShaderPrecisionFlagInvalid ? invalidPrecision : null,
            failure.RejectedValue);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(true, ShaderValidationRefusal.ShaderPayloadKindUnknown)]
    [InlineData(false, ShaderValidationRefusal.MslSourceInvalid)]
    public void TypedComputeReportsInvalidPayload(bool unknownKind, ShaderValidationRefusal reason)
    {
        using var device = Open();
        ulong owner = Assert.IsType<CppGpuDevice>(device).Handle;
        const uint unknownPayload = 42;
        ReadOnlySpan<byte> bytes = [0xff, 0xfe];
        var kind = unknownKind ? (khaoz_gpu_shader_payload_kind)unknownPayload : KHAOZ_GPU_SHADER_PAYLOAD_MSL;

        var (status, _, refusal) = NativeGpuShader.CreateCompute(owner, kind, bytes, "work"u8, [], (1, 1, 1), false);
        var failure = Assert.Throws<ShaderValidationArgumentException>(() => CppGpuCall.Check(status, in refusal, "compute program"));

        Assert.Equal(reason, failure.Reason);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.Equal(unknownKind ? unknownPayload : (uint?)null, failure.RejectedValue);
        Assert.Equal(unknownKind ? null : bytes.Length, failure.ByteLength);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(ShaderValidationRefusal.ShaderBindingKindInvalid)]
    [InlineData(ShaderValidationRefusal.ShaderBindingVisibilityInvalid)]
    [InlineData(ShaderValidationRefusal.MetalBindingNamespaceMismatch)]
    [InlineData(ShaderValidationRefusal.MetalBindingIndexDuplicate)]
    public void TypedComputeReportsBindingIdentifiers(ShaderValidationRefusal reason)
    {
        using var device = Open();
        ulong owner = Assert.IsType<CppGpuDevice>(device).Handle;
        var binding = NativeGpuShader.Binding(2, 4, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER, (uint)KHAOZ_GPU_SHADER_COMPUTE, 3);
        khaoz_gpu_shader_binding_v2[] bindings = reason switch
        {
            ShaderValidationRefusal.ShaderBindingKindInvalid => [binding with { kind = 42 }],
            ShaderValidationRefusal.ShaderBindingVisibilityInvalid => [binding with { stages = (uint)KHAOZ_GPU_SHADER_FRAGMENT }],
            ShaderValidationRefusal.MetalBindingNamespaceMismatch => [binding with { metal_namespace = (uint)KHAOZ_GPU_METAL_NAMESPACE_TEXTURE }],
            ShaderValidationRefusal.MetalBindingIndexDuplicate => [binding with { binding = 3 }, binding],
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        };
        var rejected = bindings[^1];
        bool metal = reason is ShaderValidationRefusal.MetalBindingNamespaceMismatch or ShaderValidationRefusal.MetalBindingIndexDuplicate;

        var (status, _, refusal) = NativeGpuShader.CreateCompute(owner, KHAOZ_GPU_SHADER_PAYLOAD_MSL,
            "kernel void work() {}"u8, "work"u8, bindings, (1, 1, 1), false);
        var failure = Assert.Throws<ShaderValidationArgumentException>(() => CppGpuCall.Check(status, in refusal, "compute program"));

        Assert.Equal(reason, failure.Reason);
        Assert.Equal((GpuShaderStages)rejected.stages, failure.Stage);
        Assert.Equal(rejected.set, failure.Set);
        Assert.Equal(rejected.binding, failure.Binding);
        Assert.Equal((GpuResourceKind)rejected.kind, failure.ResourceKind);
        Assert.Equal(metal ? rejected.metal_namespace : (uint?)null, failure.MetalNamespace);
        Assert.Equal(metal ? rejected.metal_index : (uint?)null, failure.MetalIndex);
        AssertValidated(device);
    }
}
