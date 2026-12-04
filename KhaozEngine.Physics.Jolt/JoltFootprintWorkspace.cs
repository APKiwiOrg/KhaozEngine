using System;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltFootprintWorkspace
{
    private readonly bool _canSupply;
    private int _suppliedLoan;

    internal JoltFootprintWorkspace() => Proof = new();

    internal JoltFootprintWorkspace(int curvedWorkLimit)
    {
        Proof = new(curvedWorkLimit);
        _canSupply = true;
    }

    internal SupportFootprintProof Proof { get; }
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();

    internal void EnterSuppliedLoan()
    {
        if (!_canSupply || Interlocked.CompareExchange(ref _suppliedLoan, 1, 0) != 0)
            throw new InvalidOperationException("A supplied footprint workspace must be provisioned for testing and have no active loan.");
    }

    internal void ExitSuppliedLoan()
    {
        try { Proof.TrimOversizedGeometry(); }
        finally { Volatile.Write(ref _suppliedLoan, 0); }
    }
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
