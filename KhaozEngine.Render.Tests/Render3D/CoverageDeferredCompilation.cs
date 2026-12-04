using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Render3D;

internal abstract class CoverageDeferredCompilation(IDisposable inner, bool fail, GpuShaderStages stage,
    Action? beforeJoin = null) : IDisposable
{
    readonly ShaderValidationException? failure = fail
        ? new(ShaderValidationRefusal.D3D11FxcRejected, "Synthetic deferred FXC refusal.") { Stage = stage } : null;
    internal ShaderValidationException? Failure => failure;
    internal bool Fails => failure is not null;
    internal bool Disposed { get; private set; }
    internal bool NativeConsumed { get; private set; }
    public void EnsureCompilationReady() { beforeJoin?.Invoke(); Join(); }
    void Join()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        if (failure is not null) throw failure;
    }
    internal void Bind() { Join(); NativeConsumed = true; }
    internal bool RefuseNextDisposal { get; set; }
    public void Dispose()
    {
        if (RefuseNextDisposal)
        {
            RefuseNextDisposal = false;
            throw new InvalidOperationException("Synthetic deferred coverage cleanup refusal.");
        }
        Disposed = true;
        inner.Dispose();
    }
}

internal sealed class CoverageDeferredShaderSet(IGpuShaderSet inner, bool fail, Action? beforeJoin)
    : CoverageDeferredCompilation(inner, fail, GpuShaderStages.Vertex, beforeJoin), IGpuShaderSet
{
    internal IGpuShaderSet Inner => inner;
}

internal sealed class CoverageDeferredComputeShader(IGpuComputeShader inner, bool fail)
    : CoverageDeferredCompilation(inner, fail, GpuShaderStages.Compute), IGpuComputeShader
{
    internal IGpuComputeShader Inner => inner;
    public uint ThreadGroupSizeX { get { EnsureCompilationReady(); return inner.ThreadGroupSizeX; } }
    public uint ThreadGroupSizeY { get { EnsureCompilationReady(); return inner.ThreadGroupSizeY; } }
    public uint ThreadGroupSizeZ { get { EnsureCompilationReady(); return inner.ThreadGroupSizeZ; } }
}

internal interface ICoverageDeferredPipeline { void Bind(); }
internal sealed class CoverageDeferredGraphicsPipeline(IGpuPipeline inner, CoverageDeferredShaderSet shader)
    : IGpuPipeline, ICoverageDeferredPipeline
{
    internal IGpuPipeline Inner => inner;
    public void Bind() => shader.Bind();
    public void EnsureDeviceReady() => shader.EnsureCompilationReady();
    public void Dispose() => inner.Dispose();
}
internal sealed class CoverageDeferredComputePipeline(IGpuComputePipeline inner, CoverageDeferredComputeShader shader)
    : IGpuComputePipeline, ICoverageDeferredPipeline
{
    internal IGpuComputePipeline Inner => inner;
    public void Bind() => shader.Bind();
    public void Dispose() => inner.Dispose();
}
