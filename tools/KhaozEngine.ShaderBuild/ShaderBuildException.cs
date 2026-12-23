using System;

namespace KhaozEngine.ShaderBuild;

/// <summary>Why the shader build refused, for callers that act on the reason.</summary>
public enum ShaderBuildFailure
{
    ToolchainMissing,
    ToolchainVersion,
    DigestMismatch,
    DownloadFailed,
    CompileFailed,
    ManifestInvalid,
    MetalIndexInStreamRange,
    ToolTimedOut,
    InvalidParallelism,
    InvalidSharedCache,
    StructuredStorageUnsupported,
    ResourcePlacementUnsupported,
    AmbiguousFragmentEntryPoint,
    StrictDiagnostics,
    ResourceKindUnsupported,
    VertexInputFormatUnsupported,
}

/// <summary>A shader build refusal carrying its reason and the identifiers a person needs to fix it.</summary>
public sealed class ShaderBuildException : Exception
{
    public ShaderBuildException(
        ShaderBuildFailure failure,
        string message,
        Uri? assetUrl = null,
        string? overrideVariable = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
        AssetUrl = assetUrl;
        OverrideVariable = overrideVariable;
    }

    public ShaderBuildFailure Failure { get; }

    /// <summary>The pinned toolchain download the refusal concerns, when there is one.</summary>
    public Uri? AssetUrl { get; }

    /// <summary>The environment variable that can resolve the refusal, when applicable.</summary>
    public string? OverrideVariable { get; }

    /// <summary>The manifest program the refusal concerns, when there is one.</summary>
    public string? ProgramId { get; init; }

    /// <summary>The manifest variant the refusal concerns, empty for a program without variants.</summary>
    public string? Variant { get; init; }

    /// <summary>The shader parameter the refusal concerns, when there is one.</summary>
    public string? Parameter { get; init; }

    /// <summary>The entry point the refusal concerns, when there is one.</summary>
    public string? EntryPoint { get; init; }

    /// <summary>The shader target the refusal concerns, when known.</summary>
    public SlangTarget? Target { get; init; }

    /// <summary>The entry point varying the refusal concerns, when there is one.</summary>
    public string? Varying { get; init; }
}
