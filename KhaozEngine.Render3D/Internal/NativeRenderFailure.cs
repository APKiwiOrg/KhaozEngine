using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_assets_reason;
using static KhaozEngine.Native.Interop.khaoz_render_reason;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct NativeRenderFailure(int Status, khaoz_render_refusal Details, GpuBackendKind Backend)
{
    internal khaoz_render_record_results RecordResults { get; init; }

    internal void ThrowIfFailed()
    {
        if (Status != 0) throw ToException();
    }

    internal NativeRendererException ToException(uint? programIndex = null, string? programId = null,
        string? programVariant = null)
    {
        NativeRendererRefusal? asset = (khaoz_assets_reason)Details.reason switch
        {
            KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE => NativeRendererRefusal.AssetDescriptorSize,
            KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION => NativeRendererRefusal.AssetDescriptorVersion,
            KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD => NativeRendererRefusal.AssetDescriptorField,
            KHAOZ_ASSETS_REASON_STALE => NativeRendererRefusal.AssetTokenStale,
            KHAOZ_ASSETS_REASON_KIND => NativeRendererRefusal.AssetTokenKind,
            KHAOZ_ASSETS_REASON_IN_USE => NativeRendererRefusal.AssetInUse,
            KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED => NativeRendererRefusal.AssetProgramRequired,
            KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT => NativeRendererRefusal.AssetProgramLayout,
            KHAOZ_ASSETS_REASON_GPU_FAILURE => NativeRendererRefusal.AssetGpuFailure,
            KHAOZ_ASSETS_REASON_HOST_ALLOCATION => NativeRendererRefusal.AssetHostAllocation,
            KHAOZ_ASSETS_REASON_DUPLICATE_KEY => NativeRendererRefusal.AssetDuplicateCallerKey,
            KHAOZ_ASSETS_REASON_INCOMPLETE => NativeRendererRefusal.AssetIncomplete,
            KHAOZ_ASSETS_REASON_SUBMITTED => NativeRendererRefusal.AssetSubmitted,
            _ => null,
        };
        var nativeReason = (khaoz_render_reason)Details.reason;
        bool effectRow = nativeReason is >= KHAOZ_RENDER_REASON_EFFECT_BLEND and <= KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY;
        NativeRendererRefusal reason = asset ?? (effectRow ? NativeRendererRefusal.PacketMalformed : nativeReason switch
        {
            KHAOZ_RENDER_REASON_FEATURE_UNPORTED => NativeRendererRefusal.FeatureUnported,
            KHAOZ_RENDER_REASON_PACKED_IMAGE_KIND => NativeRendererRefusal.PackedImageKind,
            KHAOZ_RENDER_REASON_PACKED_IMAGE_CAPACITY => NativeRendererRefusal.PackedImageCapacity,
            KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_KIND => NativeRendererRefusal.RecordedDiagnosticsKind,
            KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY => NativeRendererRefusal.RecordedDiagnosticsCapacity,
            KHAOZ_RENDER_REASON_FRAME_NOT_RECORDED => NativeRendererRefusal.FrameNotRecorded,
            KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED => NativeRendererRefusal.FrameNotPrepared,
            KHAOZ_RENDER_REASON_HOST_OUTPUT_DESCRIPTION => NativeRendererRefusal.HostOutputDescription,
            KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE => NativeRendererRefusal.RecordGpuFailure,
            >= KHAOZ_RENDER_REASON_PACKET_BUFFER and <= KHAOZ_RENDER_REASON_BLOCK_MISSING
                => NativeRendererRefusal.PacketMalformed,
            >= KHAOZ_RENDER_REASON_ENVIRONMENT_DISC_COUNT and <= KHAOZ_RENDER_REASON_SKIN_BONE_RANGE
                or >= KHAOZ_RENDER_REASON_WATER_DISC_COUNT and <= KHAOZ_RENDER_REASON_OUTLINE_PART_BONES
                or >= KHAOZ_RENDER_REASON_FOLIAGE_SLOT and <= KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR
                => NativeRendererRefusal.PacketMalformed,
            KHAOZ_RENDER_REASON_SKIN_BONE_INDEX => NativeRendererRefusal.SkinBoneIndex,
            KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE => NativeRendererRefusal.DescriptorSize,
            KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION => NativeRendererRefusal.DescriptorVersion,
            KHAOZ_RENDER_REASON_DESCRIPTOR_BACKEND => NativeRendererRefusal.DescriptorBackend,
            KHAOZ_RENDER_REASON_RESOURCE_RETIREMENT => NativeRendererRefusal.ResourceRetirement,
            KHAOZ_RENDER_REASON_PROGRAM_MALFORMED => NativeRendererRefusal.ProgramMalformed,
            KHAOZ_RENDER_REASON_PROGRAM_DUPLICATE => NativeRendererRefusal.ProgramDuplicate,
            KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN => NativeRendererRefusal.ProgramUnknown,
            KHAOZ_RENDER_REASON_PROGRAM_CREATION => NativeRendererRefusal.ProgramCreation,
            KHAOZ_RENDER_REASON_PROGRAM_BACKEND_MISMATCH => NativeRendererRefusal.ProgramBackendMismatch,
            KHAOZ_RENDER_REASON_PROGRAM_HOST_ALLOCATION => NativeRendererRefusal.ProgramHostAllocation,
            KHAOZ_RENDER_REASON_DEVICE_STALE => NativeRendererRefusal.DeviceTokenStale,
            KHAOZ_RENDER_REASON_DEVICE_KIND => NativeRendererRefusal.DeviceTokenKind,
            KHAOZ_RENDER_REASON_RENDERER_STALE => NativeRendererRefusal.RendererTokenStale,
            KHAOZ_RENDER_REASON_RENDERER_KIND => NativeRendererRefusal.RendererTokenKind,
            KHAOZ_RENDER_REASON_WRONG_THREAD => NativeRendererRefusal.WrongThread,
            KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE => NativeRendererRefusal.DeviceUnavailable,
            KHAOZ_RENDER_REASON_OUTPUT_REQUIRED => NativeRendererRefusal.OutputRequired,
            KHAOZ_RENDER_REASON_NONE when Status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
                => NativeRendererRefusal.OutOfMemory,
            _ => NativeRendererRefusal.NativeFailure,
        });
        bool packet = reason == NativeRendererRefusal.PacketMalformed;
        bool namesPacketRow = effectRow || nativeReason is KHAOZ_RENDER_REASON_SKIN_BONE_COUNT
            or KHAOZ_RENDER_REASON_SKIN_BONE_RANGE or KHAOZ_RENDER_REASON_OUTLINE_PART_RANGE or KHAOZ_RENDER_REASON_OUTLINE_PART_BONES
            or >= KHAOZ_RENDER_REASON_FOLIAGE_SLOT and <= KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR;
        bool carriesExpectedAndActual = packet || reason is NativeRendererRefusal.ProgramBackendMismatch
            or NativeRendererRefusal.PackedImageCapacity or NativeRendererRefusal.RecordedDiagnosticsCapacity
            or NativeRendererRefusal.SkinBoneIndex or NativeRendererRefusal.AssetIncomplete
            || reason is >= NativeRendererRefusal.AssetDescriptorSize and <= NativeRendererRefusal.AssetInUse;
        return new NativeRendererException(reason, $"The native renderer refused the operation ({reason}).")
        {
            Backend = Backend,
            Feature = Details.feature == 0 ? null : (NativeRendererFeature)Details.feature,
            RendererToken = Details.renderer,
            DeviceToken = Details.device,
            HostTargetToken = reason == NativeRendererRefusal.RecordGpuFailure ? Details.expected : 0,
            HostCommandListToken = reason == NativeRendererRefusal.RecordGpuFailure ? Details.actual : 0,
            RecordGpuReason = reason == NativeRendererRefusal.RecordGpuFailure ? Details.descriptor_value : null,
            DescriptorValue = namesPacketRow || reason is NativeRendererRefusal.DescriptorSize or NativeRendererRefusal.DescriptorVersion
                or NativeRendererRefusal.DescriptorBackend or NativeRendererRefusal.SkinBoneIndex
                ? Details.descriptor_value : null,
            NativeStatus = Status,
            NativeReasonCode = Details.reason,
            AssetKind = asset.HasValue && Details.block_kind != 0 ? (NativeRendererAssetKind)Details.block_kind : null,
            AssetField = reason == NativeRendererRefusal.AssetDescriptorField
                ? (NativeRendererAssetField)Details.block_index : null,
            AssetGpuReason = reason == NativeRendererRefusal.AssetGpuFailure ? Details.descriptor_value : null,
            AssetStream = reason == NativeRendererRefusal.AssetIncomplete ? Details.block_index : null,
            PacketBlockIndex = packet && Details.block_index != KhaozNative.KHAOZ_RENDER_PACKET_NO_BLOCK
                ? Details.block_index : null,
            PacketBlockKind = packet && Details.block_kind != 0 ? Details.block_kind : null,
            PackedImageKind = reason is NativeRendererRefusal.PackedImageKind or NativeRendererRefusal.PackedImageCapacity
                || (reason == NativeRendererRefusal.FrameNotPrepared && Details.descriptor_value != 0)
                ? Details.descriptor_value : null,
            RecordedDiagnosticsKind = reason is NativeRendererRefusal.FrameNotRecorded
                or NativeRendererRefusal.RecordedDiagnosticsKind or NativeRendererRefusal.RecordedDiagnosticsCapacity
                ? Details.descriptor_value : null,
            Expected = carriesExpectedAndActual ? Details.expected : null,
            Actual = carriesExpectedAndActual
                || reason is NativeRendererRefusal.AssetDuplicateCallerKey or NativeRendererRefusal.AssetSubmitted
                ? Details.actual : null,
            ProgramIndex = programIndex,
            ProgramId = programId,
            ProgramVariant = programVariant,
        };
    }
}
