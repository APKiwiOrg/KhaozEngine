using System;
using System.Threading;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static class VulkanCompilerReadAdmission
{
    internal static string? RequestRefusal(GpuPipelineCompilerReadRequest request)
        => request.MaximumExecutables is < 1 or > 64 || request.MaximumStatisticsPerExecutable is < 0 or > 256
            || request.MaximumTotalStatistics < 0
            || request.MaximumTotalStatistics > Math.Min(16384, request.MaximumExecutables * request.MaximumStatisticsPerExecutable)
            || request.MaximumTextUtf8Bytes is < 1 or > 256 || request.MaximumCompilerFlagsUtf8Bytes is < 1 or > 16384
            || request.MaximumEnumerationAttempts != 4
            ? "Invalid Vulkan compiler-read request." : null;

    internal static string? WitnessRefusal(GpuPipelineConstructionIdentity identity, GpuPipelineCompilerReadRequest request)
    {
        if (GpuDiagnosticIdentityEncoding.Utf8.GetByteCount(identity.CompilerFlags) > request.MaximumCompilerFlagsUtf8Bytes)
            return "CompilerFlags exceeds the admitted UTF-8 limit.";
        foreach (var digest in new[] { identity.PipelineSha256, identity.SourceSha256, identity.ShaderArtifactSha256,
            identity.LayoutSha256, identity.DiagnosticConfigurationSha256, identity.CodeGenerationSha256 })
        {
            if (digest.Status != GpuDiagnosticStatus.Available || !GpuDiagnosticIdentityEncoding.ValidHash(digest.Sha256))
                return "Construction correspondence identity is missing or invalid.";
        }
        return null;
    }

    internal static void Check(string operation, Action<string> checkOperation, CancellationToken cancellation, Action? requireOwner)
    {
        requireOwner?.Invoke();
        cancellation.ThrowIfCancellationRequested();
        checkOperation(operation);
        cancellation.ThrowIfCancellationRequested();
        requireOwner?.Invoke();
    }

    internal static string FailureReason(Exception error) => error is OperationCanceledException
        ? "Compiler read was cancelled." : "Compiler read failed. Actual exception retained in Failures.";
}
