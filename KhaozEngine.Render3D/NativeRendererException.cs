using System;
using System.Text;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

/// <summary>Why a native renderer operation was refused.</summary>
public enum NativeRendererRefusal
{
    FeatureUnported = 1,
    ProviderNotNative,
    PacketMalformed,
    DeviceUnavailable,
    DescriptorSize,
    DescriptorVersion,
    DeviceTokenStale,
    DeviceTokenKind,
    RendererTokenStale,
    RendererTokenKind,
    WrongThread,
    OutputRequired,
    OutOfMemory,
    NativeFailure,
    NativeLibraryUnavailable,
    HostTokenUnavailable,
    FrameNotPrepared,
    GoldenBakeRequiresManaged,
    DescriptorBackend,
    ResourceRetirement,
    ProgramMalformed,
    ProgramDuplicate,
    ProgramUnknown,
    ProgramCreation,
    ProgramBackendMismatch,
    ProgramHostAllocation,
    PackedImageKind,
    PackedImageCapacity,
    AssetDescriptorSize,
    AssetDescriptorVersion,
    AssetDescriptorField,
    AssetTokenStale,
    AssetTokenKind,
    AssetInUse,
    AssetProgramRequired,
    AssetProgramLayout,
    AssetGpuFailure,
    AssetHostAllocation,
    AssetDuplicateCallerKey,
    HostOutputDescription,
    HostTargetMismatch,
    RecordGpuFailure,
    RecordedDiagnosticsKind,
    RecordedDiagnosticsCapacity,
    FrameNotRecorded,
    LaterWaterView,
    SkinBoneIndex,
    AssetIncomplete,
    AssetSubmitted,
    SplatAlbedoReadbackRequiresManaged,
}

/// <summary>The host framebuffer field that differs from the native renderer's declaration.</summary>
public enum NativeRendererHostTargetField
{
    ColorCount = 1,
    ColorFormat,
    DepthFormat,
    SampleCount,
}

/// <summary>An asset identified by a native renderer refusal.</summary>
public enum NativeRendererAssetKind : uint
{
    Texture = 1,
    Material,
    Mesh,
    SamplingRetirement,
    GradeLook = 5,
    SkinnedMesh,
    WaterOptics,
    WaterBathymetry,
    WaterSpectrum = 9,
    InteriorField = 10,
    TextureArray = 11,
    GroundMaterial,
    FoliageBatch = 13,
    Transfer = 14,
}

/// <summary>A descriptor field identified by a native renderer asset refusal.</summary>
public enum NativeRendererAssetField : uint
{
    Width = 1,
    Height,
    Format,
    MipPolicy,
    Pixels,
    PixelBytes,
    AlphaCutoff,
    VertexStride,
    VertexCount,
    Vertices,
    VertexBytes,
    OutlineStride,
    OutlineNormals,
    OutlineBytes,
    IndexFormat,
    IndexCount,
    Indices,
    IndexBytes,
    CallerKey,
    EmissiveFactor,
    BoneCount,
    Source,
    Bounds,
    Mode,
    CascadeCount = 25,
    LayerCount,
    LevelCount,
    SuppliedLevels,
    ImageCount,
    Params,
    ParamsBytes,
    SamplerFilter,
    Program = 33,
    Instances = 34,
    InstanceCount,
    InstanceBytes,
    Patches,
    PatchCount,
    PatchBytes,
    PatchMesh,
    PatchRange,
    PatchValue,
    PatchFlags = 43,
    Reserved = 44,
    Family = 45,
    Surface,
    Kind = 47,
    Stream,
    Offset,
    Bytes,
    ByteCount,
    Reference,
    WaterDomainBytes,
    Flags = 54,
    Anchor,
}

/// <summary>A native renderer operation whose refusal can be inspected without parsing its message.</summary>
public sealed class NativeRendererException : InvalidOperationException
{
    internal NativeRendererException(NativeRendererRefusal reason, string message, Exception? inner = null)
        : base(message, inner) => Reason = reason;

    public override string Message
    {
        get
        {
            var message = new StringBuilder(base.Message);
            message.Append($" [{nameof(Reason)}={Reason}");
            Append(nameof(Feature), Feature);
            Append(nameof(AssetKind), AssetKind);
            Append(nameof(AssetField), AssetField);
            Append(nameof(ProgramIndex), ProgramIndex);
            Append(nameof(ProgramId), ProgramId);
            Append(nameof(ProgramVariant), ProgramVariant);
            Append(nameof(NativeReasonCode), NativeReasonCode);
            return message.Append(']').ToString();

            void Append(string name, object? value)
            {
                if (value is not null) message.Append($" {name}={value}");
            }
        }
    }

    public NativeRendererRefusal Reason { get; }
    public GpuBackendKind? Backend { get; internal init; }
    public NativeRendererFeature? Feature { get; internal init; }
    public ulong DeviceToken { get; internal init; }
    public ulong RendererToken { get; internal init; }
    public uint? DescriptorValue { get; internal init; }
    public int? NativeStatus { get; internal init; }
    public uint? NativeReasonCode { get; internal init; }
    public NativeRendererAssetKind? AssetKind { get; internal init; }
    public NativeRendererAssetField? AssetField { get; internal init; }
    public uint? AssetGpuReason { get; internal init; }
    /// <summary>The stream of a staged asset that is not finished, as a native stream number.</summary>
    public uint? AssetStream { get; internal init; }
    public uint? PacketBlockIndex { get; internal init; }
    public uint? PackedImageKind { get; internal init; }
    public uint? RecordedDiagnosticsKind { get; internal init; }
    public uint? PacketBlockKind { get; internal init; }
    public ulong? Expected { get; internal init; }
    public ulong? Actual { get; internal init; }
    public string? HostParameter { get; internal init; }
    public ulong HostTargetToken { get; internal init; }
    public ulong HostCommandListToken { get; internal init; }
    public NativeRendererHostTargetField? HostTargetField { get; internal init; }
    public int? HostColorAttachment { get; internal init; }
    public uint? RecordGpuReason { get; internal init; }
    public uint? ProgramIndex { get; internal init; }
    public string? ProgramId { get; internal init; }
    public string? ProgramVariant { get; internal init; }
}
