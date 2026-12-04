using System;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltProofWorkspacePool<T>(Func<T> create) : IDisposable where T : class
{
    private readonly ThreadLocal<T?> _available = new();

    internal T Rent()
    {
        var workspace = _available.Value;
        _available.Value = null;
        return workspace ?? create();
    }

    internal void Return(T workspace) => _available.Value = workspace;

    public void Dispose() => _available.Dispose();
}

internal sealed class JoltNeighborhoodWorkspace
{
    internal SupportNeighborhoodProof Proof { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
}
