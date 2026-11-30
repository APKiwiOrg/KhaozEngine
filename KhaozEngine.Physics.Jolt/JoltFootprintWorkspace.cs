using System;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltFootprintWorkspace
{
    internal SupportFootprintProof Proof { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
}

internal sealed class JoltFootprintWorkspacePool : IDisposable
{
    private readonly ThreadLocal<JoltFootprintWorkspace?> _available = new();

    internal JoltFootprintWorkspace Rent()
    {
        var workspace = _available.Value;
        _available.Value = null;
        return workspace ?? new();
    }

    internal void Return(JoltFootprintWorkspace workspace) => _available.Value = workspace;

    public void Dispose() => _available.Dispose();
}
