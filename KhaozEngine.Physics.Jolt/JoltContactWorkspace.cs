using System;
using System.Collections.Generic;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltContactWorkspace
{
    private readonly List<List<PhysicsContactSample>> _samples = [];

    internal CapsuleContactSampleAccumulator Accumulator { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
    internal CapsuleFeatureMeshClosest Mesh { get; } = new(retainIncidence: false);
    internal CapsuleFeaturePolyhedraClosest Polyhedra { get; } = new(retainIncidence: false, exactAxialProjection: true);

    internal List<PhysicsContactSample> Samples(int leaf)
    {
        if (leaf == _samples.Count) _samples.Add([]);
        var samples = _samples[leaf];
        samples.Clear();
        return samples;
    }

    internal void Clear()
    {
        Accumulator.Reset(0);
        Mesh.Clear();
        Polyhedra.Candidates.Clear();
    }
}

internal sealed class JoltContactWorkspacePool : IDisposable
{
    private readonly ThreadLocal<JoltContactWorkspace?> _available = new();

    internal JoltContactWorkspace Rent()
    {
        var workspace = _available.Value;
        _available.Value = null;
        return workspace ?? new();
    }

    internal void Return(JoltContactWorkspace workspace)
    {
        workspace.Clear();
        _available.Value = workspace;
    }

    public void Dispose() => _available.Dispose();
}
