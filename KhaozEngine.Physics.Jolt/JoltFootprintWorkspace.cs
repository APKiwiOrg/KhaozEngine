using System;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltFootprintWorkspace
{
    private JoltPhysicsWorld.FootprintLoanIdentity? _identity;

    internal JoltFootprintWorkspace() => Proof = new();

    internal JoltFootprintWorkspace(int curvedWorkLimit, JoltPhysicsWorld.FootprintLoanIdentity identity)
    {
        Proof = new(curvedWorkLimit);
        _identity = identity;
    }

    internal SupportFootprintProof Proof { get; }
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
    internal JoltPhysicsWorld.FootprintLoanIdentity Identity => _identity ??= new();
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
