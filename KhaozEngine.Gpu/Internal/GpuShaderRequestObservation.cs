using System;
using System.Collections.Immutable;
using System.Text;
using System.Threading;

namespace KhaozEngine.Gpu.Internal;

internal enum GpuShaderRequestRoute
{
    Bundled,
    LegacyGlsl,
}

internal readonly record struct GpuShaderRequestStage(GpuShaderStages Stage, string EntryPoint, GpuDiagnosticDigest Payload);

internal readonly record struct GpuShaderRequest(GpuBackendKind Backend, GpuShaderRequestRoute Route,
    string? ProgramId, string? Variant, GpuShaderCompileOptions Options, ImmutableArray<GpuShaderRequestStage> Stages);

internal static class GpuShaderRequestObservation
{
    static Action<GpuShaderRequest>? _observer;

    internal static Action<GpuShaderRequest>? Observer
    {
        get => Volatile.Read(ref _observer);
        set => Volatile.Write(ref _observer, value);
    }

    internal static void Observe(GpuBackendKind backend, GpuShaderProgram program)
    {
        var observer = Observer;
        if (observer is null) return;
        observer(new(backend, GpuShaderRequestRoute.Bundled, program.Id, program.Variant,
            new GpuShaderCompileOptions(program.VertexPreciseMath),
            [BundleStage(backend, GpuShaderStages.Vertex, program.Vertex),
             BundleStage(backend, GpuShaderStages.Fragment, program.Fragment)]));
    }

    internal static void Observe(GpuBackendKind backend, GpuComputeProgram program)
    {
        var observer = Observer;
        if (observer is null) return;
        observer(new(backend, GpuShaderRequestRoute.Bundled, program.Id, program.Variant, default,
            [BundleStage(backend, GpuShaderStages.Compute, program.Compute)]));
    }

    internal static void Observe(GpuBackendKind backend, string vertexGlsl, string fragmentGlsl, GpuShaderCompileOptions options)
    {
        var observer = Observer;
        if (observer is null) return;
        observer(new(backend, GpuShaderRequestRoute.LegacyGlsl, null, null, options,
            [LegacyStage(GpuShaderStages.Vertex, vertexGlsl), LegacyStage(GpuShaderStages.Fragment, fragmentGlsl)]));
    }

    internal static void Observe(GpuBackendKind backend, string computeGlsl, GpuShaderCompileOptions options)
    {
        var observer = Observer;
        if (observer is null) return;
        observer(new(backend, GpuShaderRequestRoute.LegacyGlsl, null, null, options,
            [LegacyStage(GpuShaderStages.Compute, computeGlsl)]));
    }

    static GpuShaderRequestStage LegacyStage(GpuShaderStages stage, string? text)
        => new(stage, "main", GpuDiagnosticIdentityEncoding.Bytes(Encoding.UTF8.GetBytes(text ?? ""), "glsl.utf8/1"));

    internal static GpuShaderRequestStage BundleStage(GpuBackendKind backend, GpuShaderStages stage, GpuShaderStageCode code)
        => backend switch
        {
            GpuBackendKind.VulkanNative => new(stage, "main",
                GpuDiagnosticIdentityEncoding.Bytes(code.Spirv.Span, "khaozengine.bundle-spirv/1")),
            GpuBackendKind.MetalNative => new(stage, code.EntryPoint,
                GpuDiagnosticIdentityEncoding.Text(code.Msl, "khaozengine.bundle-msl/1")),
            GpuBackendKind.Direct3D11Native => new(stage, code.EntryPoint,
                GpuDiagnosticIdentityEncoding.Text(code.Hlsl, "khaozengine.bundle-hlsl/1")),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
}
