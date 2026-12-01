using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Tests.Gpu;

internal sealed class CompiledSceneShaderTrace(GpuBackendKind expectedBackend)
{
    static readonly Lazy<GpuShaderBundle[]> ShippedBundles =
        new(() => ShippedShaderBundles.Names.Select(name => GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(name))).ToArray());

    readonly ConcurrentQueue<GpuShaderRequest> _requests = new();
    readonly ConcurrentQueue<CompiledSceneShaderRefusalException> _refusals = new();

    internal CompiledSceneShaderTrace(GpuBackendSelection selection) : this(selection.Backend)
    {
        if (selection.Source == GpuBackendSource.UnrecognizedOverride)
            throw new ArgumentOutOfRangeException(GpuBackendSelector.EnvVarName, selection.RequestedOverride,
                "Unrecognized graphics backend override.");
    }

    internal IReadOnlyList<GpuShaderRequest> Requests => _requests.ToArray();

    internal void Run(Action capture, Action<GpuShaderRequest>? beforeBackend = null)
    {
        var previous = GpuShaderRequestObservation.Observer;
        GpuShaderRequestObservation.Observer = request =>
        {
            Observe(request);
            beforeBackend?.Invoke(request);
        };
        try
        {
            capture();
            if (_refusals.TryPeek(out var refusal))
                ExceptionDispatchInfo.Throw(refusal);
        }
        finally
        {
            GpuShaderRequestObservation.Observer = previous;
        }
    }

    void Observe(GpuShaderRequest request)
    {
        _requests.Enqueue(request);
        if (request.Backend != expectedBackend)
            Refuse(CompiledSceneShaderRefusal.UnexpectedBackend, request);
        if (request.Route == GpuShaderRequestRoute.LegacyGlsl)
            Refuse(CompiledSceneShaderRefusal.LegacyGlsl, request);
        if (!MatchesEmbeddedProgram(request))
            Refuse(CompiledSceneShaderRefusal.EmbeddedPayloadMismatch, request);
    }

    void Refuse(CompiledSceneShaderRefusal reason, GpuShaderRequest request)
    {
        var refusal = new CompiledSceneShaderRefusalException(reason, request, expectedBackend);
        _refusals.Enqueue(refusal);
        throw refusal;
    }

    static bool MatchesEmbeddedProgram(GpuShaderRequest request)
    {
        if (request.Stages.IsDefaultOrEmpty || request.Stages.Any(stage => stage.Payload.Status != GpuDiagnosticStatus.Available))
            return false;
        if (request.Stages.Length == 1)
        {
            return ShippedBundles.Value.SelectMany(bundle => bundle.ComputePrograms).Any(program =>
                program.Id == request.ProgramId && program.Variant == request.Variant
                && request.Options == default
                && request.Stages[0] == GpuShaderRequestObservation.BundleStage(request.Backend, GpuShaderStages.Compute, program.Compute));
        }

        return request.Stages.Length == 2
            && ShippedBundles.Value.SelectMany(bundle => bundle.Programs).Any(program =>
                program.Id == request.ProgramId && program.Variant == request.Variant
                && request.Options == new GpuShaderCompileOptions(program.VertexPreciseMath)
                && request.Stages[0] == GpuShaderRequestObservation.BundleStage(request.Backend, GpuShaderStages.Vertex, program.Vertex)
                && request.Stages[1] == GpuShaderRequestObservation.BundleStage(request.Backend, GpuShaderStages.Fragment, program.Fragment));
    }
}

public enum CompiledSceneShaderRefusal
{
    UnexpectedBackend,
    LegacyGlsl,
    EmbeddedPayloadMismatch,
}

internal sealed class CompiledSceneShaderRefusalException(
    CompiledSceneShaderRefusal reason, GpuShaderRequest request, GpuBackendKind expectedBackend)
    : InvalidOperationException($"Shader request refused ({reason}) on {request.Backend}, expected {expectedBackend}. "
        + $"{request.Route} {request.ProgramId}/{request.Variant}: "
        + string.Join(", ", request.Stages.Select(stage => $"{stage.Stage}/{stage.EntryPoint}={stage.Payload.Sha256}")))
{
    internal CompiledSceneShaderRefusal Reason { get; } = reason;
    internal GpuShaderRequest Request { get; } = request;
    internal GpuBackendKind ExpectedBackend { get; } = expectedBackend;
}
