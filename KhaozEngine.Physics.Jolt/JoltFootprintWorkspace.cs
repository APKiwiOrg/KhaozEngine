using System;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltFootprintWorkspace
{
    internal SupportFootprintProof Proof { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
}

internal sealed class JoltFootprintWorkspacePool : IDisposable
{
    private readonly JoltProofWorkspacePool<JoltFootprintWorkspace> _pool = new(static () => new());

    internal int RetainedPolygons => _pool.FirstRetained?.Proof.PolygonPool.RetainedCount ?? 0;

    internal JoltFootprintWorkspace Rent() => _pool.Rent();

    internal void Return(JoltFootprintWorkspace workspace)
    {
        try { workspace.Proof.TrimOversizedGeometry(); }
        finally { _pool.Return(workspace); }
    }

    public void Dispose() => _pool.Dispose();
}
