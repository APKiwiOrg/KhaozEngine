using System;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_assets_reason;
using static KhaozEngine.Native.Interop.khaoz_render_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.Render3D;

public sealed class NativeRendererRefusalTests
{
    [Fact]
    public void StatusOnlyRegistrationFailureHasNoProgramIdentity()
    {
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        var refusal = NativeBundlePrograms.ToRegistrationException((int)KHAOZ_ERROR_OUT_OF_MEMORY,
            default, GpuBackendKind.VulkanNative, bundle);

        Assert.Equal(NativeRendererRefusal.OutOfMemory, refusal.Reason);
        Assert.Equal((int)KHAOZ_ERROR_OUT_OF_MEMORY, refusal.NativeStatus);
        Assert.Null(refusal.ProgramIndex);
        Assert.Null(refusal.ProgramId);
        Assert.Null(refusal.ProgramVariant);
    }

    [Theory]
    [InlineData((uint)KHAOZ_RENDER_REASON_DESCRIPTOR_BACKEND, NativeRendererRefusal.DescriptorBackend, 77u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_RESOURCE_RETIREMENT, NativeRendererRefusal.ResourceRetirement, null)]
    [InlineData((uint)KHAOZ_RENDER_REASON_BLOCK_KIND, NativeRendererRefusal.PacketMalformed, null)]
    [InlineData((uint)KHAOZ_RENDER_REASON_SKIN_BONE_COUNT, NativeRendererRefusal.PacketMalformed, 77u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_SKIN_BONE_RANGE, NativeRendererRefusal.PacketMalformed, 77u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_OUTLINE_PART_RANGE, NativeRendererRefusal.PacketMalformed, 77u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_OUTLINE_PART_BONES, NativeRendererRefusal.PacketMalformed, 77u)]
    public void MapsRendererRefusalAndItsIdentifiers(uint reason, NativeRendererRefusal expected, uint? descriptorValue)
    {
        var details = new khaoz_render_refusal { reason = reason, device = 21, renderer = 37, descriptor_value = 77 };
        var refusal = new NativeRenderFailure(-1, details, GpuBackendKind.VulkanNative).ToException();

        Assert.Equal(expected, refusal.Reason);
        Assert.Equal(descriptorValue, refusal.DescriptorValue);
        Assert.Equal(reason, refusal.NativeReasonCode);
        Assert.Equal(21ul, refusal.DeviceToken);
        Assert.Equal(37ul, refusal.RendererToken);
    }

    [Theory]
    [InlineData((uint)KHAOZ_RENDER_REASON_EFFECT_BLEND, 43u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_TRAIL_SAMPLE_RANGE, 45u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT, 45u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_EFFECT_TEXTURE_KEY, 48u)]
    public void MalformedEffectRowsKeepTheirPacketIdentifiers(uint reason, uint kind)
    {
        var details = new khaoz_render_refusal
        {
            reason = reason, block_index = 3, block_kind = kind, descriptor_value = 2,
            expected = 4, actual = 1,
        };
        var refusal = new NativeRenderFailure((int)KHAOZ_ERROR_INVALID_ARGUMENT, details,
            GpuBackendKind.VulkanNative).ToException();

        Assert.Equal(NativeRendererRefusal.PacketMalformed, refusal.Reason);
        Assert.Equal((3u, kind, 2u), (refusal.PacketBlockIndex, refusal.PacketBlockKind, refusal.DescriptorValue));
        Assert.Equal((4ul, 1ul), (refusal.Expected, refusal.Actual));
    }

    [Fact]
    public void ASkinThatLeavesItsPaletteNamesTheVertexAndTheMesh()
    {
        var details = new khaoz_render_refusal
        {
            reason = (uint)KHAOZ_RENDER_REASON_SKIN_BONE_INDEX, descriptor_value = 7, expected = 128, actual = 41,
        };
        var refusal = new NativeRenderFailure(-1, details, GpuBackendKind.VulkanNative).ToException();

        Assert.Equal(NativeRendererRefusal.SkinBoneIndex, refusal.Reason);
        Assert.Equal((7u, 128ul, 41ul), (refusal.DescriptorValue, refusal.Expected, refusal.Actual));
    }

    [Theory]
    [InlineData((uint)KHAOZ_RENDER_REASON_FRAME_NOT_RECORDED, (int)KHAOZ_ERROR_INVALID_ARGUMENT,
        NativeRendererRefusal.FrameNotRecorded, 0u, false)]
    [InlineData((uint)KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_KIND, (int)KHAOZ_ERROR_INVALID_ARGUMENT,
        NativeRendererRefusal.RecordedDiagnosticsKind, 0u, false)]
    [InlineData((uint)KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY, (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY,
        NativeRendererRefusal.RecordedDiagnosticsCapacity, 101u, true)]
    public void RecordedDiagnosticsRefusalsKeepTheirStructuredIdentifiers(uint reason,
        int status, NativeRendererRefusal expected, uint kind, bool hasByteCounts)
    {
        var details = new khaoz_render_refusal
        {
            reason = reason, device = 21, renderer = 37, descriptor_value = kind, expected = 16, actual = 4,
        };
        var refusal = new NativeRenderFailure(status, details, GpuBackendKind.VulkanNative).ToException();

        Assert.Equal(expected, refusal.Reason);
        Assert.Equal(kind, refusal.RecordedDiagnosticsKind);
        Assert.Equal(21ul, refusal.DeviceToken);
        Assert.Equal(37ul, refusal.RendererToken);
        Assert.Equal(hasByteCounts ? 16ul : null, refusal.Expected);
        Assert.Equal(hasByteCounts ? 4ul : null, refusal.Actual);
    }

    [Theory]
    [InlineData((uint)KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE, NativeRendererRefusal.AssetDescriptorSize, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION, NativeRendererRefusal.AssetDescriptorVersion, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD, NativeRendererRefusal.AssetDescriptorField, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_STALE, NativeRendererRefusal.AssetTokenStale, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_KIND, NativeRendererRefusal.AssetTokenKind, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_IN_USE, NativeRendererRefusal.AssetInUse, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED, NativeRendererRefusal.AssetProgramRequired, false)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT, NativeRendererRefusal.AssetProgramLayout, false)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_GPU_FAILURE, NativeRendererRefusal.AssetGpuFailure, false)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_HOST_ALLOCATION, NativeRendererRefusal.AssetHostAllocation, false)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_DUPLICATE_KEY, NativeRendererRefusal.AssetDuplicateCallerKey, false)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_INCOMPLETE, NativeRendererRefusal.AssetIncomplete, true)]
    [InlineData((uint)KHAOZ_ASSETS_REASON_SUBMITTED, NativeRendererRefusal.AssetSubmitted, false)]
    public void AssetRefusalsKeepTheirStructuredIdentifiers(uint reason, NativeRendererRefusal expected, bool hasValues)
    {
        var details = new khaoz_render_refusal
        {
            reason = reason,
            device = 21,
            renderer = 37,
            block_kind = (uint)khaoz_assets_kind.KHAOZ_ASSETS_MESH,
            block_index = (uint)khaoz_assets_field.KHAOZ_ASSETS_OUTLINE_STRIDE,
            expected = 12,
            actual = 16,
            descriptor_value = 25,
        };
        var refusal = new NativeRenderFailure(-1, details, GpuBackendKind.VulkanNative).ToException();

        Assert.Equal(expected, refusal.Reason);
        Assert.Equal(reason, refusal.NativeReasonCode);
        Assert.Equal(21ul, refusal.DeviceToken);
        Assert.Equal(37ul, refusal.RendererToken);
        Assert.Equal(NativeRendererAssetKind.Mesh, refusal.AssetKind);
        Assert.Equal(expected == NativeRendererRefusal.AssetDescriptorField ? NativeRendererAssetField.OutlineStride : null,
            refusal.AssetField);
        Assert.Equal(expected == NativeRendererRefusal.AssetGpuFailure ? 25u : null, refusal.AssetGpuReason);
        Assert.Equal(expected == NativeRendererRefusal.AssetIncomplete ? details.block_index : null, refusal.AssetStream);
        Assert.Equal(hasValues ? 12ul : null, refusal.Expected);
        bool hasActual = hasValues || expected is NativeRendererRefusal.AssetDuplicateCallerKey or NativeRendererRefusal.AssetSubmitted;
        Assert.Equal(hasActual ? 16ul : null, refusal.Actual);
    }

    [Fact]
    public void EveryNativeAssetKindAndFieldHasAPublicName()
    {
        Assert.All(Enum.GetValues<khaoz_assets_kind>(), kind => Assert.True(Enum.IsDefined((NativeRendererAssetKind)kind), $"{kind}"));
        Assert.All(Enum.GetValues<khaoz_assets_field>(), field => Assert.True(Enum.IsDefined((NativeRendererAssetField)field), $"{field}"));
    }

    [Fact]
    public void GradeAtlasSizeRefusalKeepsItsPublicAssetKindAndIdentifiers()
    {
        var details = new khaoz_render_refusal
        {
            reason = (uint)KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD,
            renderer = 37,
            device = 21,
            block_kind = (uint)khaoz_assets_kind.KHAOZ_ASSETS_GRADE_LOOK,
            block_index = (uint)khaoz_assets_field.KHAOZ_ASSETS_PIXEL_BYTES,
            expected = KhaozNative.KHAOZ_ASSETS_GRADE_ATLAS_BYTES,
            actual = KhaozNative.KHAOZ_ASSETS_GRADE_ATLAS_BYTES - 8,
        };
        var refusal = new NativeRenderFailure((int)KHAOZ_ERROR_INVALID_ARGUMENT, details,
            GpuBackendKind.MetalNative).ToException();

        Assert.Equal(NativeRendererAssetKind.GradeLook, refusal.AssetKind);
        Assert.Equal(NativeRendererRefusal.AssetDescriptorField, refusal.Reason);
        Assert.Equal(NativeRendererAssetField.PixelBytes, refusal.AssetField);
        Assert.Equal(details.renderer, refusal.RendererToken);
        Assert.Equal(details.device, refusal.DeviceToken);
        Assert.Equal(details.expected, refusal.Expected);
        Assert.Equal(details.actual, refusal.Actual);
    }
}
