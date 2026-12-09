using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal sealed class PhysicsLeafBoundsTree(bool indexAuthoredBounds)
{
    private Node[] _nodes = [];
    private PhysicsAabb[] _authoredBounds = [];
    private PhysicsAabb[] _sweepBounds = [];
    private ColliderLeafKey[] _keys = [];
    private Entry[] _entries = [];
    private int[] _inadmissible = [];
    private int _leafCount = -1, _nodeCount, _inadmissibleCount;
    private int _staticRoot, _dynamicRoot;
    private Node[] _finiteNodes = [];
    private int[] _unbounded = [];
    private int _unboundedCount, _finiteNodeCount, _finiteRoot;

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
        Array.Resize(ref _sweepBounds, _nodes.Length);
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
        bool sameLeaves = Matches(leaves);
        if (!sameLeaves)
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
        int unbounded = 0;
        bool sameFiniteLeaves = sameLeaves;
        for (int i = 0; i < leaves.Length; i++)
        {
            ref readonly var leaf = ref leaves[i];
            if (!PhysicsCandidateIndex.IsAdmissible(leaf))
                _inadmissible[_inadmissibleCount++] = i;
            if (indexAuthoredBounds && !leaf.Dynamic && !float.IsFinite(leaf.AuthoredDriftMetres))
            {
                if (_unbounded.Length < leaves.Length) Array.Resize(ref _unbounded, leaves.Length);
                sameFiniteLeaves &= unbounded < _unboundedCount && _unbounded[unbounded] == i;
                _unbounded[unbounded++] = i;
            }
        }
        sameFiniteLeaves &= unbounded == _unboundedCount;
        _unboundedCount = unbounded;
        if (unbounded > 0) PrepareFiniteStatics(leaves, sameFiniteLeaves);

        int authoredCount = indexAuthoredBounds && unbounded == 0 ? (_dynamicRoot < 0 ? _nodeCount : _dynamicRoot) : 0;
        for (int i = _nodeCount - 1; i >= 0; i--)
        {
            ref var node = ref _nodes[i];
            var bounds = node.Leaf >= 0 ? leaves[node.Leaf].Bounds : Union(_nodes[i + 1].Bounds, _nodes[node.Right].Bounds);
            node = node with { Bounds = bounds };
            _sweepBounds[i] = node.Leaf >= 0 ? CapsuleSweepAperture.LeafBounds(leaves[node.Leaf]) :
                Union(_sweepBounds[i + 1], _sweepBounds[node.Right]);
            if (i < authoredCount)
                _authoredBounds[i] = node.Leaf >= 0 ? AuthoredBounds(leaves[node.Leaf]) :
                    Union(_authoredBounds[i + 1], _authoredBounds[node.Right]);
        }
    }

    private void PrepareFiniteStatics(ReadOnlySpan<AdmittedColliderLeaf> leaves, bool sameFiniteLeaves)
    {
        if (!sameFiniteLeaves)
        {
            int count = 0;
            for (int i = 0; i < leaves.Length; i++)
                if (!leaves[i].Dynamic && float.IsFinite(leaves[i].AuthoredDriftMetres))
                    _entries[count++] = new(i, leaves[i].Bounds.Lower * .5f + leaves[i].Bounds.Upper * .5f);
            _finiteNodeCount = 0;
            if (_finiteNodes.Length < 2 * count - 1) Array.Resize(ref _finiteNodes, 2 * count - 1);
            _finiteRoot = count == 0 ? -1 : Build(_entries.AsSpan(0, count), _finiteNodes, ref _finiteNodeCount);
        }

        for (int i = _finiteNodeCount - 1; i >= 0; i--)
        {
            ref var node = ref _finiteNodes[i];
            var bounds = node.Leaf >= 0 ? AuthoredBounds(leaves[node.Leaf]) :
                Union(_finiteNodes[i + 1].Bounds, _finiteNodes[node.Right].Bounds);
            node = node with { Bounds = bounds };
        }
    }

    private static PhysicsAabb AuthoredBounds(in AdmittedColliderLeaf leaf) =>
        leaf.Bounds.ExpandOutward(leaf.AuthoredDriftMetres);

    internal bool Admits(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsSelection selection) =>
        _inadmissibleCount <= CapsuleGeneralSweepPolicy.MaximumUnproved && ExcludesUnproved(leaves, selection);

    internal bool TrySelect(ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsAabb bounds, in PhysicsSelection selection,
        Span<int> candidates, int limit, out int count, bool useSweepBounds)
    {
        count = 0;
        ReadOnlySpan<PhysicsAabb> alternateBounds = useSweepBounds ? _sweepBounds : default;
        var work = new TraversalWork(CapsuleGeneralSweepPolicy.MaximumNodes, CapsuleGeneralSweepPolicy.MaximumCallbacks);
        if (_staticRoot >= 0 && selection.Filter.Mobility != QueryMobility.Dynamics &&
            !Visit(_staticRoot, leaves, bounds, selection, candidates, limit, ref count, ref work, _nodes, alternateBounds))
            return false;

        work.Nodes = 0;
        return _dynamicRoot < 0 || selection.Filter.Mobility == QueryMobility.Statics || selection.StaticTarget is not null ||
            Visit(_dynamicRoot, leaves, bounds, selection, candidates, limit, ref count, ref work, _nodes, alternateBounds);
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
        if (_unboundedCount > PhysicsCandidateIndex.MaximumStaticEvidenceWork) return false;
        foreach (int index in _unbounded.AsSpan(0, _unboundedCount))
            if (selection.Allows(leaves[index])) return false;

        var work = new TraversalWork(remaining, remaining);
        int root = _unboundedCount == 0 ? _staticRoot : _finiteRoot;
        bool complete = root < 0 || Visit(root, leaves, bounds, selection, candidates, candidates.Length, ref count,
            ref work, _unboundedCount == 0 ? _nodes : _finiteNodes, _unboundedCount == 0 ? _authoredBounds : default);
        remaining -= work.Nodes;
        return complete;
    }

    private bool Visit(int index, ReadOnlySpan<AdmittedColliderLeaf> leaves, in PhysicsAabb bounds,
        in PhysicsSelection selection, Span<int> candidates, int limit, ref int count, ref TraversalWork work,
        ReadOnlySpan<Node> nodes, ReadOnlySpan<PhysicsAabb> alternateBounds = default)
    {
        if (work.Nodes == work.MaximumNodes) return false;
        work.Nodes++;
        ref readonly var node = ref nodes[index];
        var indexed = alternateBounds.IsEmpty ? node.Bounds : alternateBounds[index];
        if (!indexed.Intersects(bounds)) return true;
        if (node.Leaf >= 0)
        {
            if (++work.Callbacks > work.MaximumCallbacks) return false;
            if (!selection.Allows(leaves[node.Leaf])) return true;
            if (count == limit) return false;
            if (count < candidates.Length) candidates[count] = node.Leaf;
            count++;
            return true;
        }
        return Visit(index + 1, leaves, bounds, selection, candidates, limit, ref count, ref work, nodes, alternateBounds) &&
            Visit(node.Right, leaves, bounds, selection, candidates, limit, ref count, ref work, nodes, alternateBounds);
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
        return count == 0 ? -1 : Build(_entries.AsSpan(0, count), _nodes, ref _nodeCount);
    }

    private static int Build(Span<Entry> entries, Node[] nodes, ref int nodeCount)
    {
        int index = nodeCount++;
        if (entries.Length == 1)
        {
            nodes[index] = new(entries[0].Leaf, 0, default);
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
        Build(entries[..half], nodes, ref nodeCount);
        int right = Build(entries[half..], nodes, ref nodeCount);
        nodes[index] = new(-1, right, default);
        return index;
    }

    private static int Compare(float a, float b, int first, int second) =>
        a == b ? first.CompareTo(second) : a.CompareTo(b);

    private static PhysicsAabb Union(in PhysicsAabb a, in PhysicsAabb b) =>
        new(Vector3.Min(a.Lower, b.Lower), Vector3.Max(a.Upper, b.Upper));
}
