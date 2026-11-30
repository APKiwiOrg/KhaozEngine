using System;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltFootprintWorkspace
{
    internal int PeakPolygons { get; set; }
    internal SupportFootprintProof Proof { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
}

internal sealed class JoltFootprintWorkspacePool : IDisposable
{
    private readonly ThreadLocal<JoltFootprintWorkspace?> _available = new();

    internal int LastPeakPolygons => _available.Value?.PeakPolygons ?? 0;
    internal int RetainedPolygons => _available.Value?.Proof.PolygonPool.RetainedCount ?? 0;

    internal JoltFootprintWorkspace Rent()
    {
        var workspace = _available.Value;
        _available.Value = null;
        return workspace ?? new();
    }

    internal void Return(JoltFootprintWorkspace workspace)
    {
        workspace.PeakPolygons = workspace.Proof.PolygonPool.RetainedCount;
        workspace.Proof.TrimOversizedGeometry();
        _available.Value = workspace;
    }

    public void Dispose() => _available.Dispose();
}
