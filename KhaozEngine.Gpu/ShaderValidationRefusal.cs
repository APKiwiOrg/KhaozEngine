namespace KhaozEngine.Gpu;

/// <summary>Why ShaderValidation refused an operation.</summary>
public enum ShaderValidationRefusal
{
    /// <summary>Refuses a compute module without a literal local-size execution mode.</summary>
    ComputeLocalSizeMissing,

    /// <summary>Refuses a compute local size requiring specialization constant evaluation.</summary>
    ComputeLocalSizeSpecialized,

    /// <summary>Refuses a shader translation after a structured cross-compiler failure is caught.</summary>
    CrossCompileFailed,

    /// <summary>Refuses a SPIRV-Cross context that cannot be created.</summary>
    CrossContextCreationFailed,

    /// <summary>Refuses a failed SPIRV-Cross native operation.</summary>
    CrossNativeCallFailed,

    /// <summary>Refuses successful FXC compilation that produced no bytecode.</summary>
    D3D11FxcOutputEmpty,

    /// <summary>Refuses emitted HLSL rejected by FXC.</summary>
    D3D11FxcRejected,

    /// <summary>Refuses a holed user-semantic sequence that the native compiler can miscompile.</summary>
    D3D11UserSemanticHole,

    /// <summary>Refuses reflection of an empty compiled vertex module.</summary>
    D3D11VertexModuleEmpty,

    /// <summary>Refuses a vertex module whose compiled signature cannot be reflected.</summary>
    D3D11VertexReflectionFailed,

    /// <summary>Refuses GLSL source that fails compilation to SPIR-V.</summary>
    FrontEndCompileFailed,

    /// <summary>Refuses a front-end compiler initialization that returns null.</summary>
    FrontEndCompilerInitializationFailed,

    /// <summary>Refuses a failed native front-end compile result.</summary>
    FrontEndNativeCompileFailed,

    /// <summary>Refuses front-end compile options initialization that returns null.</summary>
    FrontEndOptionsInitializationFailed,

    /// <summary>Refuses front-end compilation that returns no native result.</summary>
    FrontEndResultMissing,

    /// <summary>Refuses a Metal shader resource use with no declared binding.</summary>
    MetalBindingIndexInvalid,

    /// <summary>Refuses a Metal resource argument whose index disagrees with authored binding order.</summary>
    MetalBindingOrderMismatch,

    /// <summary>Refuses emitted Metal buffer kinds that disagree with reflected binding order.</summary>
    MetalBufferKindOrderMismatch,

    /// <summary>Refuses a cached resource use whose stage has no source payload.</summary>
    MetalCachedStageMissing,

    /// <summary>Refuses a compute pipeline rejected by the native Metal device.</summary>
    MetalComputePipelineRejected,

    /// <summary>Refuses a nil native depth-stencil state during pipeline construction.</summary>
    MetalDepthStateUnavailable,

    /// <summary>Refuses an emitted Metal entry point without an argument list.</summary>
    MetalEntryArgumentsMissing,

    /// <summary>Refuses an emitted Metal entry point with an unclosed argument list.</summary>
    MetalEntryArgumentsUnclosed,

    /// <summary>Refuses an emitted Metal entry point whose function name cannot be read.</summary>
    MetalEntryNameUnreadable,

    /// <summary>Refuses emitted MSL with no entry point for the requested stage.</summary>
    MetalEntryPointMissing,

    /// <summary>Refuses a graphics pipeline rejected by the native Metal device.</summary>
    MetalGraphicsPipelineRejected,

    /// <summary>Refuses a Metal helper buffer or memory argument outside the authored index scheme.</summary>
    MetalHelperBufferUnnumbered,

    /// <summary>Refuses a pipeline layout array whose length differs from shader reflection.</summary>
    MetalLayoutCountMismatch,

    /// <summary>Refuses a resource layout whose element count differs from shader reflection.</summary>
    MetalLayoutElementCountMismatch,

    /// <summary>Refuses a resource layout whose element kind differs from shader reflection.</summary>
    MetalLayoutKindMismatch,

    /// <summary>Refuses a compiled Metal library without the parsed entry-point function.</summary>
    MetalLibraryFunctionMissing,

    /// <summary>Refuses emitted MSL rejected by the native Metal library compiler.</summary>
    MetalLibraryRejected,

    /// <summary>Refuses shader or pipeline descriptor creation when the Objective-C class is unavailable.</summary>
    MetalNativeClassUnavailable,

    /// <summary>Refuses a Metal program stage that the program does not contain.</summary>
    MetalProgramStageMissing,

    /// <summary>Refuses a Metal program that is neither a compute stage nor a vertex and fragment pair.</summary>
    MetalProgramStageShapeInvalid,

    /// <summary>Refuses a repeated resource use in one Metal stage or two logical bindings sharing a physical argument index.</summary>
    MetalResourceUseDuplicate,

    /// <summary>Refuses a cross-compiled Metal stage with no resource-use list.</summary>
    MetalResourceUseListMissing,

    /// <summary>Refuses an emitted resource use naming an undeclared set.</summary>
    MetalSetIndexInvalid,

    /// <summary>Refuses a reflected vertex resource buffer colliding with vertex stream indices.</summary>
    MetalVertexBufferCollision,

    /// <summary>Refuses a vertex stream count outside the Metal argument table capacity.</summary>
    MetalVertexStreamCountInvalid,

    /// <summary>Refuses a reflected resource kind absent from the GPU contract mirror.</summary>
    ReflectionResourceKindUnsupported,

    /// <summary>Refuses a reflected vertex input format absent from the GPU contract mirror.</summary>
    ReflectionVertexFormatUnsupported,

    /// <summary>Refuses a truncated or non-advancing SPIR-V instruction.</summary>
    SpirvInstructionMalformed,

    /// <summary>Refuses bytes that cannot form the required SPIR-V word or module layout.</summary>
    SpirvLengthInvalid,

    /// <summary>Refuses a SPIR-V module with the wrong magic number.</summary>
    SpirvMagicInvalid,

    /// <summary>Refuses an unfamiliar precise MSL multiplication helper. Operation names the helper.</summary>
    PreciseMslHelperUnsupported,

    /// <summary>Refuses a shader bundle of another format name or version.</summary>
    BundleFormatUnsupported,

    /// <summary>Refuses a shader bundle that is unreadable, has a malformed field, or has a program whose bindings do not form a layout.</summary>
    BundleCorrupt,

    /// <summary>Refuses a lookup of a program id the bundle does not contain.</summary>
    BundleProgramUnknown,

    /// <summary>Refuses a lookup of a variant the program does not have.</summary>
    BundleVariantUnknown,

    /// <summary>Refuses pipeline layouts that do not match a compiled program's bindings one to one by set, binding and kind.</summary>
    BundleLayoutMismatch,

    /// <summary>Refuses a compiled program whose HLSL register differs from the one its layout position gives.</summary>
    D3D11RegisterMismatch,

    /// <summary>Refuses an assembly that embeds no shader bundle resource.</summary>
    BundleMissing,

    /// <summary>Refuses a bundle lookup whose requested program kind differs from the existing key's kind.</summary>
    BundleProgramKindMismatch,

    /// <summary>Refuses a bundled Metal buffer index outside 0 through 15.</summary>
    MetalBundleBufferIndexOutOfRange,

    /// <summary>Refuses a vertex shader input location missing from the pipeline layout.</summary>
    VertexInputMissing,

    /// <summary>Refuses a vertex shader input whose numeric class differs from the vertex attribute format.</summary>
    VertexInputTypeMismatch,

    /// <summary>Refuses a stage in the wrong position in a shader program.</summary>
    ProgramStageMismatch,

    /// <summary>Refuses an unknown shader payload kind.</summary>
    ShaderPayloadKindUnknown,

    /// <summary>Refuses stages with different payload kinds in one graphics program.</summary>
    ShaderPayloadKindsMismatch,

    /// <summary>Refuses an empty or invalid UTF-8 Metal shader source.</summary>
    MslSourceInvalid,

    /// <summary>Refuses a missing, overlong or invalid UTF-8 entry name.</summary>
    ShaderEntryPointInvalid,

    /// <summary>Refuses a precision flag outside the binary range.</summary>
    ShaderPrecisionFlagInvalid,

    /// <summary>Refuses a shader binding with an unknown resource kind.</summary>
    ShaderBindingKindInvalid,

    /// <summary>Refuses a shader binding with empty or incompatible stage visibility.</summary>
    ShaderBindingVisibilityInvalid,

    /// <summary>Refuses a repeated logical set and slot in one program.</summary>
    ShaderBindingSlotDuplicate,

    /// <summary>Refuses a Metal argument namespace that differs from the one required by the resource kind.</summary>
    MetalBindingNamespaceMismatch,

    /// <summary>Refuses a repeated Metal argument index within one namespace.</summary>
    MetalBindingIndexDuplicate,

    /// <summary>Refuses a zero workgroup dimension or one whose cumulative product exceeds UInt32.MaxValue.</summary>
    WorkgroupDimensionInvalid,
}
