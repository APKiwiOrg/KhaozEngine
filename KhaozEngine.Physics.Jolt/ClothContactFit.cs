using System;
using System.Numerics;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class ClothContactFit
{
    internal const float MaxCorrection = .004f;
    private const float Clearance = .000008f;
    private readonly WearableClothBind _bind;
    private readonly WearableClothTriangle[] _faces;
    private readonly WearableClothDetail?[] _embedding;
    private readonly Vector3[] _push;
    private ClothFaceTree? _tree;

    internal ClothContactFit(in WearableClothBind bind, int visibleVertices)
    {
        _bind = bind;
        _faces = bind.VisibleFaces.Length == 0 ? bind.Faces : bind.VisibleFaces;
        _embedding = new WearableClothDetail?[visibleVertices];
        foreach (var detail in bind.Detail)
            _embedding[detail.Vertex] = detail;
        _push = new Vector3[bind.Nodes.Length];
    }

    internal bool TryProject(ReadOnlySpan<Vector3> surface, ReadOnlySpan<WearableClothSupport> supports,
        ReadOnlySpan<Vector3> raw, Span<Vector3> candidate, ref int broad, ref int narrow, out WearableClothFitFailure failure)
    {
        Array.Clear(_push);
        failure = WearableClothFitFailure.None;
        var tree = _tree ??= new(_faces, surface);
        tree.Refit(surface, surface);
        Span<int> stack = stackalloc int[32];
        foreach (var support in supports)
        {
            if (support.Radius <= 0)
                continue;
            Bounds bounds = Sweep(support, support);
            int count = 1;
            stack[0] = 0;
            while (count > 0)
            {
                int index = stack[--count];
                if (broad == ClothVisibleSurfaceOracle.MaxBroadVisits)
                {
                    failure = WearableClothFitFailure.WorkLimit;
                    return false;
                }
                broad++;
                if (!bounds.Overlaps(tree.BranchBounds(index)))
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
                    int faceId = tree.FaceAt(j);
                    ref readonly Bounds faceBounds = ref tree.FaceBounds(faceId);
                    if (!bounds.Overlaps(faceBounds) || !MayReach(faceBounds, support, support, Clearance))
                        continue;
                    if (narrow == ClothVisibleSurfaceOracle.MaxNarrowCandidates)
                    {
                        failure = WearableClothFitFailure.WorkLimit;
                        return false;
                    }

                    narrow++;
                    var face = _faces[faceId];
                    float signed = CapsuleSeparation(Read(surface, face), support, out Vector3 outward, out Vector3 weights);
                    if (signed >= Clearance)
                        continue;
                    AddWitness(face, weights, Clearance - signed, outward);
                }
            }
        }

        bool moved = false;
        for (int i = 0; i < candidate.Length; i++)
        {
            Vector3 target = candidate[i] + _push[i];
            Vector3 total = target - raw[i];
            float length = total.Length();
            if (length > MaxCorrection)
                target = raw[i] + total * (MaxCorrection / length);
            moved |= target != candidate[i];
            candidate[i] = target;
        }
        if (!moved)
            failure = WearableClothFitFailure.NoCorrection;
        else if (!KeepsStrain(candidate))
            failure = WearableClothFitFailure.ExcessStrain;
        return failure == WearableClothFitFailure.None;
    }

    private void AddWitness(WearableClothTriangle face, Vector3 weights, float depth, Vector3 normal)
    {
        Span<int> indices = stackalloc int[9];
        Span<float> coefficients = stackalloc float[9];
        int count = 0;
        Map(face.A, weights.X, indices, coefficients, ref count);
        Map(face.B, weights.Y, indices, coefficients, ref count);
        Map(face.C, weights.Z, indices, coefficients, ref count);

        float effectiveMass = 0;
        float prior = 0;
        for (int i = 0; i < count; i++)
        {
            int node = indices[i];
            float weight = coefficients[i];
            effectiveMass += InverseMass(node) * weight * weight;
            prior += weight * Vector3.Dot(_push[node], normal);
        }
        if (!(effectiveMass > 0) || depth <= prior)
            return;
        float step = (depth - prior) / effectiveMass;
        for (int i = 0; i < count; i++)
        {
            int node = indices[i];
            _push[node] += (step * coefficients[i] * InverseMass(node)) * normal;
        }
    }

    private void Map(int vertex, float weight, Span<int> indices, Span<float> coefficients, ref int count)
    {
        if (_embedding[vertex] is { } map)
        {
            var face = _bind.Faces[map.Face];
            Merge(face.A, weight * map.Weights.X, indices, coefficients, ref count);
            Merge(face.B, weight * map.Weights.Y, indices, coefficients, ref count);
            Merge(face.C, weight * map.Weights.Z, indices, coefficients, ref count);
        }
        else if (_bind.Detail.Length == 0 && vertex < _push.Length)
        {
            Merge(vertex, weight, indices, coefficients, ref count);
        }
    }

    private static void Merge(int node, float weight, Span<int> indices, Span<float> coefficients, ref int count)
    {
        if (weight <= 0)
            return;
        int index = indices[..count].IndexOf(node);
        if (index < 0)
        {
            index = count++;
            indices[index] = node;
            coefficients[index] = 0;
        }
        coefficients[index] += weight;
    }

    private float InverseMass(int node) => _bind.Nodes[node].MaxDistance > 0 ? _bind.Nodes[node].InverseMass : 0;

    private bool KeepsStrain(ReadOnlySpan<Vector3> nodes)
    {
        if (_bind.Edges.Length > 0)
        {
            foreach (var edge in _bind.Edges)
                if (!Fits(nodes[edge.A], nodes[edge.B], edge.RestLength))
                    return false;
        }
        else
        {
            foreach (var face in _bind.Faces)
                if (!FitsRest(nodes, face.A, face.B) || !FitsRest(nodes, face.B, face.C) ||
                    !FitsRest(nodes, face.C, face.A))
                    return false;
        }
        return true;

        static bool Fits(Vector3 a, Vector3 b, float length) => Vector3.DistanceSquared(a, b) <=
            (1.02f * length) * (1.02f * length);
    }

    private bool FitsRest(ReadOnlySpan<Vector3> nodes, int a, int b)
    {
        float length = 1.02f * Vector3.Distance(_bind.Nodes[a].Rest, _bind.Nodes[b].Rest);
        return Vector3.DistanceSquared(nodes[a], nodes[b]) <= length * length;
    }
}
