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
                var bytes = new byte[source.Length];
                return Convert.TryFromBase64String(source, bytes, out int written)
                    ? GpuDiagnosticIdentityEncoding.Bytes(bytes.AsSpan(0, written), encoding) : null;
            default:
                return null;
        }
    }
}
