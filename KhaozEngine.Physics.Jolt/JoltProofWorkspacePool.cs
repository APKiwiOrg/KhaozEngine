using System;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltProofWorkspacePool<T>(Func<T> create) : IDisposable where T : class
{
    private const int MaximumRetainedDepth = 4;
    private readonly ThreadLocal<Reader> _readers = new(static () => new Reader());

    internal T? FirstRetained => _readers.IsValueCreated ? _readers.Value!.Retained[0] : null;

    internal T Rent()
    {
        var reader = _readers.Value!;
        int depth = reader.Depth;
        var workspace = depth < MaximumRetainedDepth ? reader.Retained[depth] ??= create() : create();
        reader.Depth++;
        return workspace;
    }

    internal void Return(T workspace)
    {
        var reader = _readers.Value!;
        int depth = --reader.Depth;
        System.Diagnostics.Debug.Assert(depth >= 0 && (depth >= MaximumRetainedDepth ||
            ReferenceEquals(reader.Retained[depth], workspace)));
    }

    public void Dispose() => _readers.Dispose();

    private sealed class Reader
    {
        internal readonly T?[] Retained = new T[MaximumRetainedDepth];
        internal int Depth;
    }
}

internal sealed class JoltNeighborhoodWorkspace
{
    internal SupportNeighborhoodProof Proof { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
}
