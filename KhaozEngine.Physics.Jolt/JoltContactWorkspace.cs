using System;
using System.Collections.Generic;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltContactWorkspace
{
    private readonly List<List<PhysicsContactSample>> _samples = [];

    private JoltSeamAxisPredicate? _seamPredicate;
    internal JoltSeamAxisPredicate SeamPredicate => _seamPredicate ??= new();
    private JoltConvexContactPredicate? _convexPredicate;
    internal JoltConvexContactPredicate ConvexPredicate => _convexPredicate ??= new();

    internal CapsuleContactSampleAccumulator Accumulator { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
    internal CapsuleFeatureMeshClosest Mesh { get; } = new(retainIncidence: false, excludeFrontSideCrossings: true);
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
    private readonly JoltProofWorkspacePool<JoltContactWorkspace> _pool = new(static () => new());

    internal JoltContactWorkspace Rent() => _pool.Rent();

    internal void Return(JoltContactWorkspace workspace)
    {
        try { workspace.Clear(); }
        finally { _pool.Return(workspace); }
    }

    public void Dispose() => _pool.Dispose();
}
