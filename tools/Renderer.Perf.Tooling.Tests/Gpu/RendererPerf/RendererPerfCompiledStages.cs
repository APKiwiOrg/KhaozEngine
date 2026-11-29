using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

/// <summary>The stage sources a capture records for a compiled program, as each backend's construction identity names them.</summary>
internal static class RendererPerfCompiledStages
{
    internal const string Glsl = "glsl.utf8/1";
    internal const string BundleSpirv = "khaozengine.bundle-spirv/1";
    internal const string BundleMsl = "khaozengine.bundle-msl/1";
    internal const string BundleHlsl = "khaozengine.bundle-hlsl/1";

    // Captured sources are text, so the SPIR-V a Vulkan identity digests as bytes is recorded as base64.
    internal static (string Stage, string EntryPoint, string Source)[] For(GpuShaderProgram program, GpuBackendKind backend) => backend switch
    {
        GpuBackendKind.VulkanNative =>
            [("vertex", "main", Convert.ToBase64String(program.Vertex.Spirv.Span)), ("fragment", "main", Convert.ToBase64String(program.Fragment.Spirv.Span))],
        GpuBackendKind.MetalNative =>
            [("vertex", program.Vertex.EntryPoint, program.Vertex.Msl), ("fragment", program.Fragment.EntryPoint, program.Fragment.Msl)],
        GpuBackendKind.Direct3D11Native =>
            [("vertex", program.Vertex.EntryPoint, program.Vertex.Hlsl), ("pixel", program.Fragment.EntryPoint, program.Fragment.Hlsl)],
        _ => throw new NotSupportedException($"No compiled-program capture for {backend}."),
    };

    internal static (string Stage, string EntryPoint, string Source)[] For(GpuComputeProgram program, GpuBackendKind backend) => backend switch
    {
        GpuBackendKind.VulkanNative => [("compute", "main", Convert.ToBase64String(program.Compute.Spirv.Span))],
        GpuBackendKind.MetalNative => [("compute", program.Compute.EntryPoint, program.Compute.Msl)],
        GpuBackendKind.Direct3D11Native => [("compute", program.Compute.EntryPoint, program.Compute.Hlsl)],
        _ => throw new NotSupportedException($"No compiled-program capture for {backend}."),
    };

    internal static bool Matches(RendererPerfStageSource stage, GpuShaderStageCode code, string name, GpuBackendKind backend)
        => stage.Stage == name && backend switch
        {
            GpuBackendKind.VulkanNative => stage.EntryPoint == "main"
                && TryDecodeSpirv(stage.Source, out var bytes) && bytes.SequenceEqual(code.Spirv.Span),
            GpuBackendKind.MetalNative => stage.EntryPoint == code.EntryPoint && stage.Source == code.Msl,
            GpuBackendKind.Direct3D11Native => stage.EntryPoint == code.EntryPoint && stage.Source == code.Hlsl,
            _ => false,
        };

    /// <summary>The source encoding a backend's identity gives a compiled program's stages, or null for a backend without compiled programs.</summary>
    internal static string? BundleEncoding(GpuBackendKind backend) => backend switch
    {
        GpuBackendKind.VulkanNative => BundleSpirv,
        GpuBackendKind.MetalNative => BundleMsl,
        GpuBackendKind.Direct3D11Native => BundleHlsl,
        _ => null,
    };

    /// <summary>The digest of a captured source under an identity's source encoding, or null for an encoding no backend uses.</summary>
    internal static GpuDiagnosticDigest? Digest(string source, string encoding)
    {
        switch (encoding)
        {
            case Glsl or BundleMsl or BundleHlsl:
                return GpuDiagnosticIdentityEncoding.Text(source, encoding);
            case BundleSpirv:
                return TryDecodeSpirv(source, out var bytes) ? GpuDiagnosticIdentityEncoding.Bytes(bytes, encoding) : null;
            default:
                return null;
        }
    }

    static bool TryDecodeSpirv(string source, out ReadOnlySpan<byte> bytes)
    {
        var buffer = new byte[source.Length];
        bool decoded = Convert.TryFromBase64String(source, buffer, out int written);
        bytes = buffer.AsSpan(0, written);
        return decoded;
    }
}
