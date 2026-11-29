using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class ClothContactFit
{
    internal const float MaxCorrection = .004f;
    private const float Clearance = .000008f;
    private readonly WearableClothBind _bind;
    private readonly WearableClothTriangle[] _faces;
    private readonly WearableClothDetail?[] _embedding;
    private const int TermsPerFace = 9;
    private readonly Vector3[] _push;
    private readonly Vector3[] _skinNormals;
    private readonly ContactRow[] _rows = new ContactRow[ClothVisibleSurfaceOracle.MaxNarrowCandidates];
    private readonly int[] _indices = new int[ClothVisibleSurfaceOracle.MaxNarrowCandidates * TermsPerFace];
    private readonly float[] _weights = new float[ClothVisibleSurfaceOracle.MaxNarrowCandidates * TermsPerFace];
    private readonly float[] _load;
    private readonly Vector3[] _normal;
    private readonly Vector3[] _motion;
    private readonly khaoz_cloth_face_response[] _response;
    private int _rowCount;
    private readonly record struct ContactRow(int Count, Vector3 Normal, Vector3 SupportMotion, float Depth, float Mass);
    private ClothFaceTree? _tree;

    internal ClothContactFit(in WearableClothBind bind, int visibleVertices)
    {
        _bind = bind;
        _faces = bind.VisibleFaces.Length == 0 ? bind.Faces : bind.VisibleFaces;
        _embedding = new WearableClothDetail?[visibleVertices];
        foreach (var detail in bind.Detail)
            _embedding[detail.Vertex] = detail;
        _push = new Vector3[bind.Nodes.Length];
        _skinNormals = new Vector3[bind.Nodes.Length];
        _normal = new Vector3[bind.Nodes.Length];
        _motion = new Vector3[bind.Nodes.Length];
        _load = new float[bind.Nodes.Length];
        _response = new khaoz_cloth_face_response[bind.Nodes.Length];
    }

    internal ReadOnlySpan<khaoz_cloth_face_response> Response => _response;

    internal void ClearResponse()
    {
        Array.Clear(_normal);
        Array.Clear(_motion);
        Array.Clear(_load);
        Array.Clear(_response);
    }

    internal bool TryProject(ReadOnlySpan<Vector3> surface, ClothVisibleSurfaceOracle proof,
        in WearableClothPose pose, ReadOnlySpan<Vector3> raw, Span<Vector3> candidate,
        ref int broad, ref int narrow, ref int work, out WearableClothFitFailure failure)
    {
        Array.Clear(_push);
        _rowCount = 0;
        failure = WearableClothFitFailure.None;
        var tree = _tree ??= new(_faces, surface);
        tree.Refit(surface, surface);
        Span<int> stack = stackalloc int[32];
        foreach (var support in pose.Supports.Span)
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
                    float signed = CapsuleSeparation(Read(surface, face), support, out Vector3 outward,
                        out Vector3 weights, out Vector3 point);
                    if (signed >= Clearance)
                        continue;
                    Pose previous = proof.OpeningSupport(support).Pose;
                    Vector3 localPoint = Vector3.Transform(point - support.Pose.Position,
                        Quaternion.Conjugate(support.Pose.Orientation));
                    Vector3 supportMotion = point - Transform(localPoint, previous);
                    AddWitness(face, weights, Clearance - signed, outward, supportMotion);
                }
            }
        }

        var targets = pose.Skin.Span;
        ComputeSkinNormals(targets);
        bool changed = false;
        bool skinBound = false;
        for (int iteration = 0; iteration < 12 && _rowCount > 0; iteration++)
        {
            bool repeat = false;
            for (int rowIndex = 0; rowIndex < _rowCount; rowIndex++)
            {
                if (work == 0)
                {
                    failure = WearableClothFitFailure.WorkLimit;
                    return false;
                }
                work--;
                var row = _rows[rowIndex];
                int offset = rowIndex * TermsPerFace;
                float residual = row.Depth;
                for (int i = 0; i < row.Count; i++)
                    residual -= _weights[offset + i] * Vector3.Dot(_push[_indices[offset + i]], row.Normal);
                if (residual <= .000001f)
                    continue;

                for (int i = 0; i < row.Count; i++)
                {
                    int node = _indices[offset + i];
                    float mass = InverseMass(node);
                    if (mass == 0)
                        continue;
                    float step = residual * _weights[offset + i] * mass / row.Mass;
                    Vector3 proposed = Bound(node, candidate[node] + _push[node] + step * row.Normal,
                        raw[node], targets[node], ref skinBound);
                    Vector3 change = proposed - candidate[node] - _push[node];
                    if (change.LengthSquared() <= 1e-16f)
                        continue;
                    _push[node] = proposed - candidate[node];
                    float load = MathF.Max(0, Vector3.Dot(change, row.Normal));
                    _normal[node] += load * row.Normal;
                    _motion[node] += load * row.SupportMotion;
                    _load[node] += load;
                    repeat = true;
                    changed = true;
                }
            }
            foreach (var edge in _bind.Edges)
            {
                int a = edge.A, b = edge.B;
                Vector3 left = candidate[a] + _push[a], right = candidate[b] + _push[b];
                Vector3 edgeDelta = right - left;
                float length = edgeDelta.Length();
                float excess = length - (1.02f * edge.RestLength);
                float wa = InverseMass(a), wb = InverseMass(b);
                if (excess <= 0 || wa + wb <= 0)
                    continue;
                Vector3 move = (excess / ((wa + wb) * length)) * edgeDelta;
                if (wa > 0)
                    _push[a] = Bound(a, left + wa * move, raw[a], targets[a], ref skinBound) - candidate[a];
                if (wb > 0)
                    _push[b] = Bound(b, right - wb * move, raw[b], targets[b], ref skinBound) - candidate[b];
            }
            if (!repeat)
                break;
        }

        if (skinBound && HasUnresolvedRows())
        {
            failure = WearableClothFitFailure.SkinConstraint;
            return false;
        }
        for (int i = 0; i < candidate.Length; i++)
        {
            candidate[i] += _push[i];
            if (_load[i] > 0)
                _response[i] = new()
                {
                    normal = PhysicsBatch.Vector(_normal[i] / _load[i]),
                    support_motion = PhysicsBatch.Vector(_motion[i] / _load[i]),
                    load = MathF.Min(MaxCorrection, _load[i]),
                };
        }
        if (!changed)
            failure = WearableClothFitFailure.NoCorrection;
        else if (!KeepsStrain(candidate))
            failure = WearableClothFitFailure.ExcessStrain;
        return failure == WearableClothFitFailure.None;
    }

    private bool HasUnresolvedRows()
    {
        for (int rowIndex = 0; rowIndex < _rowCount; rowIndex++)
        {
            var row = _rows[rowIndex];
            int offset = rowIndex * TermsPerFace;
            float remaining = row.Depth;
            for (int i = 0; i < row.Count; i++)
                remaining -= _weights[offset + i] * Vector3.Dot(_push[_indices[offset + i]], row.Normal);
            if (remaining > .000001f)
                return true;
        }
        return false;
    }

    private Vector3 Bound(int node, Vector3 position, Vector3 opening, Vector3 target, ref bool skinBound)
    {
        var constraints = _bind.Nodes[node];
        Vector3 delta = position - opening;
        float length = delta.Length();
        if (length > MaxCorrection)
            position = opening + (MaxCorrection / length) * delta;
        delta = position - target;
        length = delta.Length();
        if (length > constraints.MaxDistance)
        {
            position = target + (constraints.MaxDistance / length) * delta;
            skinBound = true;
        }
        if (constraints.BackstopRadius > 0 && constraints.BackstopDistance < constraints.MaxDistance)
        {
            Vector3 normal = _skinNormals[node];
            Vector3 center = target - (constraints.BackstopDistance + constraints.BackstopRadius) * normal;
            delta = position - center;
            length = delta.Length();
            if (length < constraints.BackstopRadius)
            {
                position = center + constraints.BackstopRadius * (length > 0 ? delta / length : normal);
                skinBound = true;
            }
        }
        if (Vector3.DistanceSquared(position, opening) > MaxCorrection * MaxCorrection)
            return opening;
        return position;
    }

    private void ComputeSkinNormals(ReadOnlySpan<Vector3> targets)
    {
        Array.Clear(_skinNormals);
        foreach (var face in _bind.Faces)
        {
            Vector3 raw = Read(targets, face).Normal;
            float length = raw.Length();
            if (length <= 0)
                continue;
            Vector3 normal = raw / length;
            _skinNormals[face.A] += normal;
            _skinNormals[face.B] += normal;
            _skinNormals[face.C] += normal;
        }
        for (int i = 0; i < _skinNormals.Length; i++)
        {
            float length = _skinNormals[i].Length();
            if (length > 0)
                _skinNormals[i] /= length;
        }
    }

    private void AddWitness(WearableClothTriangle face, Vector3 weights, float depth, Vector3 normal, Vector3 supportMotion)
    {
        if (normal == Vector3.Zero)
            return;
        int offset = _rowCount * TermsPerFace;
        Span<int> indices = _indices.AsSpan(offset, TermsPerFace);
        Span<float> coefficients = _weights.AsSpan(offset, TermsPerFace);
        int count = 0;
        Map(face.A, weights.X, indices, coefficients, ref count);
        Map(face.B, weights.Y, indices, coefficients, ref count);
        Map(face.C, weights.Z, indices, coefficients, ref count);
        float effectiveMass = 0;
        for (int i = 0; i < count; i++)
            effectiveMass += InverseMass(indices[i]) * coefficients[i] * coefficients[i];
        if (effectiveMass > 0)
            _rows[_rowCount++] = new(count, normal, supportMotion, depth, effectiveMass);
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
