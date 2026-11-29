using System;
using System.Numerics;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal enum ClothGather { Complete, WorkLimit, InvalidInput }

/// <summary>Gathers every swept hit and closing contact of one interval, supports ordered by engine token.</summary>
internal sealed class ClothSupportContacts(WearableClothTriangle[] faces)
{
    internal const int MaxSupports = 64;

    internal readonly record struct Hit(int Support, int Face, int Facet, float Distance, float Fraction);
    internal readonly record struct Sample(int Support, int Face, float Signed, Vector3 Normal, Vector3 Weights,
        Vector3 Point);

    private readonly WearableClothSupport[] _closing = new WearableClothSupport[MaxSupports];
    private readonly WearableClothSupport[] _opening = new WearableClothSupport[MaxSupports];
    private readonly Hit[] _hits = new Hit[ClothVisibleSurfaceOracle.MaxNarrowCandidates];
    private Sample[] _samples = [];
    private ClothFaceTree? _tree;
    private int _supportCount, _hitCount, _sampleCount;

    internal ReadOnlySpan<Hit> Hits => _hits.AsSpan(0, _hitCount);
    internal ReadOnlySpan<Sample> Samples => _samples.AsSpan(0, _sampleCount);
    internal ref readonly WearableClothSupport Closing(int support) => ref _closing[support];
    internal ref readonly WearableClothSupport Opening(int support) => ref _opening[support];

    internal ClothGather Gather(ReadOnlySpan<Vector3> previous, ReadOnlySpan<Vector3> stage,
        ReadOnlySpan<WearableClothSupport> supports, ReadOnlySpan<WearableClothSupport> tracked, float reach,
        bool complete, ref int broad, ref int narrow, ref int work)
    {
        _hitCount = _sampleCount = 0;
        if (!Order(supports, tracked))
            return ClothGather.InvalidInput;
        if (_supportCount == 0)
            return ClothGather.Complete;
        if (reach > 0 && _samples.Length == 0)
            _samples = new Sample[ClothVisibleSurfaceOracle.MaxNarrowCandidates];

        var tree = _tree ??= new(faces, stage);
        tree.Refit(previous, stage);
        Span<int> stack = stackalloc int[32];
        Vector3 margin = new(reach);
        for (int support = 0; support < _supportCount; support++)
        {
            ref readonly var close = ref _closing[support];
            ref readonly var open = ref _opening[support];
            Bounds moving = Sweep(open, close);
            Bounds resting = Sweep(close, close);
            Bounds touching = new(resting.Min - margin, resting.Max + margin);
            Bounds visit = new(moving.Min - margin, moving.Max + margin);
            bool mesh = !close.Mesh.IsDefaultOrEmpty;
            int count = 1;
            stack[0] = 0;
            while (count > 0)
            {
                int index = stack[--count];
                if (broad == ClothVisibleSurfaceOracle.MaxBroadVisits)
                    return ClothGather.WorkLimit;
                broad++;
                if (!visit.Overlaps(tree.BranchBounds(index)))
                    continue;
                ref readonly var branch = ref tree.At(index);
                if (branch.Count == 0)
                {
                    stack[count++] = branch.Right;
                    stack[count++] = branch.Left;
                    continue;
                }

                for (int j = branch.First; j < branch.First + branch.Count; j++)
                {
                    int face = tree.FaceAt(j);
                    ref readonly Bounds swept = ref tree.FaceBounds(face);
                    Triangle before = Read(previous, faces[face]), after = Read(stage, faces[face]);
                    bool crossing = moving.Overlaps(swept) && MayReach(swept, open, close);
                    bool near = false;
                    if (reach > 0)
                    {
                        Bounds closed = Sweep(after, after);
                        near = touching.Overlaps(closed) && MayReach(closed, close, close, reach);
                    }
                    if (!crossing && !near)
                        continue;

                    int facets = crossing && mesh ? close.Mesh.Length : 1;
                    for (int facet = 0; facet < facets; facet++)
                    {
                        if (narrow == ClothVisibleSurfaceOracle.MaxNarrowCandidates)
                            return ClothGather.WorkLimit;
                        narrow++;
                        if (!crossing)
                            break;
                        float distance, fraction;
                        if (mesh
                            ? MeshTriangleClear(before, after, open, close, close.Mesh[facet], ref work, out distance,
                                out fraction)
                            : SupportClear(before, after, open, close, ref work, out distance, out fraction))
                            continue;
                        if (work <= 0)
                            return ClothGather.WorkLimit;
                        _hits[_hitCount++] = new(support, face, mesh ? facet : -1, distance, fraction);
                        if (!complete)
                            return ClothGather.Complete;
                    }

                    if (!near)
                        continue;
                    if (close.Radius > 0)
                    {
                        float signed = CapsuleSeparation(after, close, out Vector3 normal, out Vector3 weights,
                            out Vector3 point);
                        if (signed < reach)
                            _samples[_sampleCount++] = new(support, face, signed, normal, weights, point);
                    }
                    else
                    {
                        _samples[_sampleCount++] = new(support, face, float.NaN, default, default, default);
                    }
                }
            }
        }

        return ClothGather.Complete;
    }

    internal bool TryResolveFacets(ReadOnlySpan<Vector3> stage, float reach, ref int work)
    {
        int kept = 0;
        for (int i = 0; i < _sampleCount; i++)
        {
            Sample sample = _samples[i];
            if (float.IsNaN(sample.Signed))
            {
                if (!ClothFacetContact.TryClosest(Read(stage, faces[sample.Face]), _closing[sample.Support], reach,
                    ref work, out float signed, out Vector3 normal, out Vector3 weights, out Vector3 point))
                    return false;
                if (!(signed < reach))
                    continue;
                sample = sample with { Signed = signed, Normal = normal, Weights = weights, Point = point };
            }
            _samples[kept++] = sample;
        }
        _sampleCount = kept;
        return true;
    }

    private bool Order(ReadOnlySpan<WearableClothSupport> supports, ReadOnlySpan<WearableClothSupport> tracked)
    {
        _supportCount = supports.Length;
        for (int i = 0; i < supports.Length; i++)
        {
            ref readonly var support = ref supports[i];
            int at = i;
            while (at > 0 && Precedes(support, _closing[at - 1]))
            {
                _closing[at] = _closing[at - 1];
                at--;
            }
            _closing[at] = support;
        }

        for (int i = 0; i < _supportCount; i++)
        {
            ref readonly var close = ref _closing[i];
            _opening[i] = close;
            foreach (ref readonly var prior in tracked)
                if (prior.Body == close.Body && prior.Leaf == close.Leaf)
                {
                    _opening[i] = prior;
                    break;
                }
            if (!SameGeometry(_opening[i], close))
                return false;
        }
        return true;
    }

    private static bool Precedes(in WearableClothSupport a, in WearableClothSupport b)
    {
        if (a.Body != b.Body)
            return a.Body < b.Body;
        if (a.Leaf != b.Leaf)
            return a.Leaf < b.Leaf;
        Vector3 p = a.Pose.Position, q = b.Pose.Position;
        return p.X != q.X ? p.X < q.X : p.Y != q.Y ? p.Y < q.Y : p.Z < q.Z;
    }

    private static bool SameGeometry(in WearableClothSupport a, in WearableClothSupport b) =>
        a.Body == b.Body && a.Leaf == b.Leaf && a.Radius == b.Radius && a.Extents == b.Extents &&
        a.HullVertices.Equals(b.HullVertices) && a.HullFaces.Equals(b.HullFaces) && a.Mesh.Equals(b.Mesh);
}
