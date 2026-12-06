using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal sealed class PhysicsLeafBoundsTree(bool indexAuthoredBounds)
{
    private Node[] _nodes = [];
    private PhysicsAabb[] _authoredBounds = [];
    private ColliderLeafKey[] _keys = [];
    private Entry[] _entries = [];
    private int[] _inadmissible = [];
    private int _leafCount = -1, _nodeCount, _inadmissibleCount;
    private int _staticRoot, _dynamicRoot;

    private readonly record struct Entry(int Leaf, Vector3 Centre);
    private readonly record struct Node(int Leaf, int Right, PhysicsAabb Bounds);

    private struct TraversalWork(int maximumNodes, int maximumCallbacks)
    {
        internal readonly int MaximumNodes = maximumNodes;
        internal readonly int MaximumCallbacks = maximumCallbacks;
        internal int Nodes;
        internal int Callbacks;
    }

    private static readonly Comparison<Entry> CompareX = static (a, b) => Compare(a.Centre.X, b.Centre.X, a.Leaf, b.Leaf);
    private static readonly Comparison<Entry> CompareY = static (a, b) => Compare(a.Centre.Y, b.Centre.Y, a.Leaf, b.Leaf);
    private static readonly Comparison<Entry> CompareZ = static (a, b) => Compare(a.Centre.Z, b.Centre.Z, a.Leaf, b.Leaf);

    internal bool Ready => _leafCount >= 0;
    internal int Capacity => _keys.Length;
    private static int MaximumLeaves => (Array.MaxLength + 1) / 2;

    internal void Reserve(int count)
    {
        if (count > MaximumLeaves || _keys.Length >= count) return;
        Array.Resize(ref _keys, count);
        Array.Resize(ref _entries, count);
        Array.Resize(ref _inadmissible, count);
        Array.Resize(ref _nodes, 2 * count - 1);
        if (indexAuthoredBounds) Array.Resize(ref _authoredBounds, _nodes.Length);
    }

    internal void Prepare(ReadOnlySpan<AdmittedColliderLeaf> leaves, PhysicsLeafBoundsTree? prior)
    {
        if (leaves.Length > MaximumLeaves)
        {
            _leafCount = -1;
            return;
        }

        Reserve(leaves.Length);
        if (!Matches(leaves))
        {
            _leafCount = leaves.Length;
            _nodeCount = 0;
            if (prior is not null && prior.Matches(leaves))
            {
                _nodeCount = prior._nodeCount;
                _staticRoot = prior._staticRoot;
                _dynamicRoot = prior._dynamicRoot;
                prior._nodes.AsSpan(0, _nodeCount).CopyTo(_nodes);
            }
            else
            {
                _staticRoot = BuildMobility(leaves, dynamic: false);
                _dynamicRoot = BuildMobility(leaves, dynamic: true);
            }
            for (int i = 0; i < leaves.Length; i++)
                _keys[i] = leaves[i].Key;
        }

        _inadmissibleCount = 0;
        for (int i = 0; i < leaves.Length; i++)
            if (!PhysicsCandidateIndex.IsAdmissible(leaves[i]))
                _inadmissible[_inadmissibleCount++] = i;

        int authoredCount = indexAuthoredBounds ? (_dynamicRoot < 0 ? _nodeCount : _dynamicRoot) : 0;
        for (int i = _nodeCount - 1; i >= 0; i--)
        {
            ref var node = ref _nodes[i];
            var bounds = node.Leaf >= 0 ? leaves[node.Leaf].Bounds : Union(_nodes[i + 1].Bounds, _nodes[node.Right].Bounds);
            node = node with { Bounds = bounds };
            if (i < authoredCount)
                _authoredBounds[i] = node.Leaf >= 0 ? AuthoredBounds(leaves[node.Leaf]) :
                    Union(_authoredBounds[i + 1], _authoredBounds[node.Right]);
        }
    }

    private static PhysicsAabb AuthoredBounds(in AdmittedColliderLeaf leaf) =>
        float.IsFinite(leaf.AuthoredDriftMetres) ? leaf.Bounds.ExpandOutward(leaf.AuthoredDriftMetres) : PhysicsAabb.AllFinite;

    internal bool Admits(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsSelection selection) =>
        _inadmissibleCount <= CapsuleGeneralSweepPolicy.MaximumUnproved && ExcludesUnproved(leaves, selection);

    internal bool TrySelect(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsAabb bounds, in PhysicsSelection selection,
        Span<int> candidates, int limit, out int count)
    {
        count = 0;
        var work = new TraversalWork(CapsuleGeneralSweepPolicy.MaximumNodes, CapsuleGeneralSweepPolicy.MaximumCallbacks);
        if (_staticRoot >= 0 && selection.Filter.Mobility != QueryMobility.Dynamics &&
            !Visit(_staticRoot, leaves, bounds, selection, candidates, limit, ref count, ref work))
            return false;

        work.Nodes = 0;
        return _dynamicRoot < 0 || selection.Filter.Mobility == QueryMobility.Statics || selection.StaticTarget is not null ||
            Visit(_dynamicRoot, leaves, bounds, selection, candidates, limit, ref count, ref work);
    }

    internal bool AdmitsStaticEvidence(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsSelection selection,
        ref int remaining)
    {
        if (_inadmissibleCount > remaining) return false;
        remaining -= _inadmissibleCount;
        return ExcludesUnproved(leaves, selection);
    }

    private bool ExcludesUnproved(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsSelection selection)
    {
        foreach (int index in _inadmissible.AsSpan(0, _inadmissibleCount))
            if (selection.Allows(leaves[index])) return false;
        return true;
    }

    internal bool TrySelectStaticEvidence(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsAabb bounds,
        in PhysicsSelection selection, Span<int> candidates, ref int remaining, out int count)
    {
        count = 0;
        var work = new TraversalWork(remaining, remaining);
        bool complete = _staticRoot < 0 ||
            Visit(_staticRoot, leaves, bounds, selection, candidates, candidates.Length, ref count, ref work, _authoredBounds);
        remaining -= work.Nodes;
        return complete;
    }

    private bool Visit(int index, ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsAabb bounds,
        in PhysicsSelection selection, Span<int> candidates, int limit, ref int count, ref TraversalWork work,
        ReadOnlySpan<PhysicsAabb> authoredBounds = default)
    {
        if (work.Nodes == work.MaximumNodes) return false;
        work.Nodes++;
        ref readonly var node = ref _nodes[index];
        var indexed = authoredBounds.IsEmpty ? node.Bounds : authoredBounds[index];
        if (!indexed.Intersects(bounds)) return true;
        if (node.Leaf >= 0)
        {
            if (++work.Callbacks > work.MaximumCallbacks) return false;
            if (!selection.Allows(leaves[node.Leaf])) return true;
            if (!authoredBounds.IsEmpty && !float.IsFinite(leaves[node.Leaf].AuthoredDriftMetres)) return false;
            if (count == limit) return false;
            if (count < candidates.Length) candidates[count] = node.Leaf;
            count++;
            return true;
        }
        return Visit(index + 1, leaves, bounds, selection, candidates, limit, ref count, ref work, authoredBounds) &&
            Visit(node.Right, leaves, bounds, selection, candidates, limit, ref count, ref work, authoredBounds);
    }

    private bool Matches(ReadOnlySpan<AdmittedColliderLeaf> leaves)
    {
        if (_leafCount != leaves.Length) return false;
        for (int i = 0; i < leaves.Length; i++)
        {
            var key = leaves[i].Key;
            var old = _keys[i];
            if (old.LogicalBodyId != key.LogicalBodyId || old.LeafId != key.LeafId ||
                old.ShapeRevision != key.ShapeRevision || old.Dynamic != key.Dynamic) return false;
        }
        return true;
    }

    private int BuildMobility(ReadOnlySpan<AdmittedColliderLeaf> leaves, bool dynamic)
    {
        int count = 0;
        for (int i = 0; i < leaves.Length; i++)
        {
            ref readonly var leaf = ref leaves[i];
            if (leaf.Dynamic == dynamic)
                _entries[count++] = new(i, leaf.Bounds.Lower * .5f + leaf.Bounds.Upper * .5f);
        }
        return count == 0 ? -1 : Build(_entries.AsSpan(0, count));
    }

    private int Build(Span<Entry> entries)
    {
        int index = _nodeCount++;
        if (entries.Length == 1)
        {
            _nodes[index] = new(entries[0].Leaf, 0, default);
            return index;
        }

        Vector3 low = entries[0].Centre, high = low;
        foreach (var entry in entries)
        {
            low = Vector3.Min(low, entry.Centre);
            high = Vector3.Max(high, entry.Centre);
        }
        Vector3 spread = high - low;
        entries.Sort(spread.X >= spread.Y && spread.X >= spread.Z ? CompareX : spread.Y >= spread.Z ? CompareY : CompareZ);
        int half = entries.Length / 2;
        Build(entries[..half]);
        int right = Build(entries[half..]);
        _nodes[index] = new(-1, right, default);
        return index;
    }

    private static int Compare(float a, float b, int first, int second) =>
        a == b ? first.CompareTo(second) : a.CompareTo(b);

    private static PhysicsAabb Union(in PhysicsAabb a, in PhysicsAabb b) =>
        new(Vector3.Min(a.Lower, b.Lower), Vector3.Max(a.Upper, b.Upper));
}
