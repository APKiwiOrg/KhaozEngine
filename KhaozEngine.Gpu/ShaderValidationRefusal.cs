namespace KhaozEngine.Gpu;

/// <summary>Why compiled shader validation refused an operation.</summary>
public enum ShaderValidationRefusal
{
    /// <summary>Refuses a compute module without a literal local-size execution mode.</summary>
    ComputeLocalSizeMissing = 0,

    /// <summary>Refuses a compute local size requiring specialization constant evaluation.</summary>
    ComputeLocalSizeSpecialized = 1,

    /// <summary>Refuses successful FXC compilation that produced no bytecode.</summary>
    D3D11FxcOutputEmpty = 5,

    /// <summary>Refuses emitted HLSL rejected by FXC.</summary>
    D3D11FxcRejected = 6,

    /// <summary>Refuses a holed user-semantic sequence that the native compiler can miscompile.</summary>
    D3D11UserSemanticHole = 7,

    /// <summary>Refuses reflection of an empty compiled vertex module.</summary>
    D3D11VertexModuleEmpty = 8,

    /// <summary>Refuses a vertex module whose compiled signature cannot be reflected.</summary>
    D3D11VertexReflectionFailed = 9,

    /// <summary>Refuses a Metal shader resource use with no declared binding.</summary>
    MetalBindingIndexInvalid = 15,

    /// <summary>Refuses a compute pipeline rejected by the native Metal device.</summary>
    MetalComputePipelineRejected = 19,

    /// <summary>Refuses a nil native depth-stencil state during pipeline construction.</summary>
    MetalDepthStateUnavailable = 20,

    /// <summary>Refuses a graphics pipeline rejected by the native Metal device.</summary>
    MetalGraphicsPipelineRejected = 25,

    /// <summary>Refuses a pipeline layout array whose length differs from shader reflection.</summary>
    MetalLayoutCountMismatch = 27,

    /// <summary>Refuses a resource layout whose element count differs from shader reflection.</summary>
    MetalLayoutElementCountMismatch = 28,

    /// <summary>Refuses a resource layout whose element kind differs from shader reflection.</summary>
    MetalLayoutKindMismatch = 29,

    /// <summary>Refuses a compiled Metal library without the parsed entry-point function.</summary>
    MetalLibraryFunctionMissing = 30,

    /// <summary>Refuses emitted MSL rejected by the native Metal library compiler.</summary>
    MetalLibraryRejected = 31,

    /// <summary>Refuses shader or pipeline descriptor creation when the Objective-C class is unavailable.</summary>
    MetalNativeClassUnavailable = 32,

    /// <summary>Refuses a Metal program stage that the program does not contain.</summary>
    MetalProgramStageMissing = 33,

    /// <summary>Refuses a repeated resource use in one Metal stage or two logical bindings sharing a physical argument index.</summary>
    MetalResourceUseDuplicate = 35,

    /// <summary>Refuses a reflected vertex resource buffer colliding with vertex stream indices.</summary>
    MetalVertexBufferCollision = 38,

    /// <summary>Refuses a vertex stream count outside the Metal argument table capacity.</summary>
    MetalVertexStreamCountInvalid = 39,

    /// <summary>Refuses a truncated or non-advancing SPIR-V instruction.</summary>
    SpirvInstructionMalformed = 42,

    /// <summary>Refuses bytes that cannot form the required SPIR-V word or module layout.</summary>
    SpirvLengthInvalid = 43,

    /// <summary>Refuses a SPIR-V module with the wrong magic number.</summary>
    SpirvMagicInvalid = 44,

    /// <summary>Refuses a shader bundle of another format name or version.</summary>
    BundleFormatUnsupported = 46,

    /// <summary>Refuses a shader bundle that is unreadable, has a malformed field, or has a program whose bindings do not form a layout.</summary>
    BundleCorrupt = 47,

    /// <summary>Refuses a lookup of a program id the bundle does not contain.</summary>
    BundleProgramUnknown = 48,

    /// <summary>Refuses a lookup of a variant the program does not have.</summary>
    BundleVariantUnknown = 49,

    /// <summary>Refuses pipeline layouts that do not match a compiled program's bindings one to one by set, binding and kind.</summary>
    BundleLayoutMismatch = 50,

    /// <summary>Refuses a compiled program whose HLSL register differs from the one its layout position gives.</summary>
    D3D11RegisterMismatch = 51,

    /// <summary>Refuses an assembly that embeds no shader bundle resource.</summary>
    BundleMissing = 52,

    /// <summary>Refuses a bundle lookup whose requested program kind differs from the existing key's kind.</summary>
    BundleProgramKindMismatch = 53,

    /// <summary>Refuses a bundled Metal buffer index outside 0 through 15.</summary>
    MetalBundleBufferIndexOutOfRange = 54,

    /// <summary>Refuses a vertex shader input location missing from the pipeline layout.</summary>
    VertexInputMissing = 55,

    /// <summary>Refuses a vertex shader input whose numeric class differs from the vertex attribute format.</summary>
    VertexInputTypeMismatch = 56,

    /// <summary>Refuses a stage in the wrong position in a shader program.</summary>
    ProgramStageMismatch = 57,

    /// <summary>Refuses an unknown shader payload kind.</summary>
    ShaderPayloadKindUnknown = 58,

    /// <summary>Refuses stages with different payload kinds in one graphics program.</summary>
    ShaderPayloadKindsMismatch = 59,

    /// <summary>Refuses an empty or invalid UTF-8 Metal shader source.</summary>
    MslSourceInvalid = 60,

    /// <summary>Refuses a missing, overlong or invalid UTF-8 entry name.</summary>
    ShaderEntryPointInvalid = 61,

    /// <summary>Refuses a precision flag outside the binary range.</summary>
    ShaderPrecisionFlagInvalid = 62,

    /// <summary>Refuses a shader binding with an unknown resource kind.</summary>
    ShaderBindingKindInvalid = 63,

    /// <summary>Refuses a shader binding with empty or incompatible stage visibility.</summary>
    ShaderBindingVisibilityInvalid = 64,

    /// <summary>Refuses a repeated logical set and slot in one program.</summary>
    ShaderBindingSlotDuplicate = 65,

    /// <summary>Refuses a Metal argument namespace that differs from the one required by the resource kind.</summary>
    MetalBindingNamespaceMismatch = 66,

    /// <summary>Refuses a repeated Metal argument index within one namespace.</summary>
    MetalBindingIndexDuplicate = 67,

    /// <summary>Refuses a zero workgroup dimension or one whose cumulative product exceeds UInt32.MaxValue.</summary>
    WorkgroupDimensionInvalid = 68,
}
