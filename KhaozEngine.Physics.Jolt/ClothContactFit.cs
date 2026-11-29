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
    private readonly Vector3[] _velocities;
    private readonly Vector3[] _friction;
    private readonly float[] _loads;
    private readonly khaoz_cloth_face_response[] _response;
    private readonly SweptRow[] _swept = new SweptRow[MaxFitPasses];
    internal const int MaxFitPasses = 4;
    private int _rowCount, _sweptCount;
    private readonly record struct SweptRow(WearableClothTriangle Face, Vector3 Weights, Vector3 Normal,
        Vector3 Motion, float Load, ulong Support, uint Leaf);
    private readonly record struct ContactRow(int Count, Vector3 Normal, Vector3 SupportMotion, float Depth, float Mass, float Load, ulong Support, float Separation);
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
        _velocities = new Vector3[bind.Nodes.Length];
        _friction = new Vector3[bind.Nodes.Length];
        _loads = new float[bind.Nodes.Length];
        _response = new khaoz_cloth_face_response[bind.Nodes.Length];
    }

    internal ReadOnlySpan<khaoz_cloth_face_response> Response => _response;

    internal readonly record struct Witness(ulong Support, Vector3 Normal, Vector3 SupportMotion, float Load,
        int[] Nodes, float[] Weights);

    internal Witness[] CaptureWitnesses()
    {
        var capture = new Witness[_rowCount];
        for (int r = 0; r < capture.Length; r++)
        {
            var row = _rows[r];
            int start = r * TermsPerFace;
            capture[r] = new(row.Support, row.Normal, row.SupportMotion, row.Load,
                _indices.AsSpan(start, row.Count).ToArray(), _weights.AsSpan(start, row.Count).ToArray());
        }
        return capture;
    }

    internal bool HasResponse { get; private set; }

    internal void ClearResponse()
    {
        _rowCount = _sweptCount = 0;
        HasResponse = false;
        Array.Clear(_response);
    }

    internal bool TryProject(ReadOnlySpan<Vector3> surface, ClothVisibleSurfaceOracle proof,
        in WearableClothPose pose, ReadOnlySpan<Vector3> raw, Span<Vector3> candidate,
        ref int broad, ref int narrow, ref int work, ref int edgeBudget, out WearableClothFitFailure failure)
    {
        Array.Clear(_push);
        if (!Collect(surface, proof, pose, Clearance, false, ref broad, ref narrow, ref work, out failure))
            return false;
        AddSweptWitness(surface, proof);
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
                    repeat = true;
                    changed = true;
                }
            }
            if (edgeBudget < _bind.Edges.Length)
            {
                failure = WearableClothFitFailure.WorkLimit;
                return false;
            }
            edgeBudget -= _bind.Edges.Length;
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
            candidate[i] += _push[i];
        if (!changed)
            failure = WearableClothFitFailure.NoCorrection;
        else if (!KeepsStrain(candidate))
            failure = WearableClothFitFailure.ExcessStrain;
        return failure == WearableClothFitFailure.None;
    }

    private void AddSweptWitness(ReadOnlySpan<Vector3> surface, ClothVisibleSurfaceOracle proof)
    {
        var witness = proof.Witness;
        float fraction = witness.Fraction;
        var support = proof.WitnessSupport;
        if (proof.OpeningVisible.IsEmpty || fraction is <= 0 or >= 1 || support.Radius <= 0 ||
            support.Body != witness.Support || witness.SignedDistance >= 0)
            return;

        var opening = proof.OpeningSupport(support);
        Pose impact = new(Vector3.Lerp(opening.Pose.Position, support.Pose.Position, fraction),
            Quaternion.Slerp(opening.Pose.Orientation, support.Pose.Orientation, fraction));
        var face = _faces[witness.Face];
        var triangle = Read(proof.OpeningVisible, face).At(Read(surface, face), fraction);
        float signed = CapsuleSeparation(triangle, support with { Pose = impact }, out Vector3 normal,
            out Vector3 weights, out Vector3 point);
        if (signed >= Clearance || normal == Vector3.Zero)
            return;

        float openingGap = CapsuleSeparation(Read(proof.OpeningVisible, face), opening, out _, out _, out _);
        float load = MathF.Max(0, MathF.Min(0, openingGap) - signed);
        Vector3 local = Vector3.Transform(point - impact.Position, Quaternion.Conjugate(impact.Orientation));
        Vector3 motion = Transform(local, support.Pose) - Transform(local, opening.Pose);
        AddWitness(face, weights, (Clearance - signed) / fraction, normal, motion, load, support.Body);
        var row = new SweptRow(face, weights, normal, motion, load, support.Body, support.Leaf);
        for (int i = 0; i < _sweptCount; i++)
        {
            var prior = _swept[i];
            if (prior.Face == face && prior.Support == support.Body && prior.Leaf == support.Leaf &&
                Vector3.Dot(prior.Normal, normal) > .999f && Vector3.DistanceSquared(prior.Weights, weights) < .0001f)
            {
                if (load > prior.Load)
                    _swept[i] = row;
                return;
            }
        }
        _swept[_sweptCount++] = row;
    }

    private bool Collect(ReadOnlySpan<Vector3> surface, ClothVisibleSurfaceOracle proof, in WearableClothPose pose,
        float reach, bool includeFacets, ref int broad, ref int narrow, ref int work, out WearableClothFitFailure failure)
    {
        _rowCount = 0;
        failure = WearableClothFitFailure.None;
        var tree = _tree ??= new(_faces, surface);
        tree.Refit(surface, surface);
        Span<int> stack = stackalloc int[32];
        foreach (var support in pose.Supports.Span)
        {
            if (support.Radius <= 0 && !includeFacets)
                continue;
            Bounds sweep = Sweep(support, support);
            Vector3 margin = new(reach);
            Bounds bounds = new(sweep.Min - margin, sweep.Max + margin);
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
                    if (!bounds.Overlaps(faceBounds) || !MayReach(faceBounds, support, support, reach))
                        continue;
                    if (narrow == ClothVisibleSurfaceOracle.MaxNarrowCandidates)
                    {
                        failure = WearableClothFitFailure.WorkLimit;
                        return false;
                    }

                    narrow++;
                    var face = _faces[faceId];
                    var triangle = Read(surface, face);
                    float signed;
                    Vector3 outward, weights, point;
                    if (support.Radius > 0)
                        signed = CapsuleSeparation(triangle, support, out outward, out weights, out point);
                    else if (!ClothFacetContact.TryClosest(triangle, support, reach, ref work, out signed,
                        out outward, out weights, out point))
                    {
                        failure = WearableClothFitFailure.WorkLimit;
                        return false;
                    }
                    if (signed >= reach)
                        continue;
                    Pose previous = proof.OpeningSupport(support).Pose;
                    Vector3 localPoint = Vector3.Transform(point - support.Pose.Position,
                        Quaternion.Conjugate(support.Pose.Orientation));
                    Vector3 supportMotion = point - Transform(localPoint, previous);
                    float load = 0;
                    if (!proof.OpeningVisible.IsEmpty)
                    {
                        var oldFace = Read(proof.OpeningVisible, face);
                        var newFace = Read(surface, face);
                        Vector3 travel = weights.X * (newFace.A - oldFace.A) + weights.Y * (newFace.B - oldFace.B) +
                            weights.Z * (newFace.C - oldFace.C) - supportMotion;
                        load = Math.Clamp(-Vector3.Dot(travel, outward), 0, reach - signed);
                    }
                    AddWitness(face, weights, reach - signed, outward, supportMotion, load, support.Body);
                }
            }
        }

        return true;
    }

    internal bool SolveVelocity(ReadOnlySpan<Vector3> surface, ClothVisibleSurfaceOracle proof,
        in WearableClothPose pose, ReadOnlySpan<khaoz_cloth_vertex> particles, ref int broad, ref int narrow, ref int work)
    {
        if (!Collect(surface, proof, pose, _bind.HalfThickness + Clearance, true, ref broad, ref narrow, ref work, out _))
            return false;
        if (_sweptCount > _rows.Length - _rowCount)
            return false;
        foreach (var hit in _swept.AsSpan(0, _sweptCount))
            AddWitness(hit.Face, hit.Weights, 0, hit.Normal, hit.Motion, hit.Load, hit.Support, hit.Load);
        if (_rowCount == 0)
            return true;
        Array.Clear(_friction);
        Array.Clear(_loads);
        for (int i = 0; i < particles.Length; i++)
            _velocities[i] = JoltPhysicsWorld.Vector(particles[i].velocity) / WearableClothSession.TickHz;
        for (int iteration = 0; iteration < 12; iteration++)
        {
            bool active = false;
            for (int r = 0; r < _rowCount; r++)
            {
                if (work-- <= 0)
                    return false;
                var row = _rows[r];
                int offset = r * TermsPerFace;
                Vector3 relative = -row.SupportMotion;
                bool particleFriction = false;
                for (int j = 0; j < row.Count; j++)
                {
                    int node = _indices[offset + j];
                    relative += _weights[offset + j] * _velocities[node];
                    var particle = particles[node].contact;
                    particleFriction |= row.Support != 0 && particle.support == row.Support &&
                        particle.normal_response > 0 && Vector3.Dot(row.Normal, JoltPhysicsWorld.Vector(particle.normal)) > .99f;
                }
                float normalTravel = Vector3.Dot(relative, row.Normal);
                float inward = row.Separation - normalTravel;
                Vector3 friction = Vector3.Zero;
                if (iteration == 0 && row.Load > 0 && !particleFriction)
                {
                    Vector3 tangent = relative - normalTravel * row.Normal;
                    float length = tangent.Length();
                    if (length > 0)
                        friction = -MathF.Min(.001f, length <= _bind.StaticFriction * row.Load ?
                            length : MathF.Min(length, _bind.KineticFriction * row.Load)) / length * tangent;
                }
                if (inward <= Roundoff && friction == Vector3.Zero)
                    continue;
                active = true;
                for (int j = 0; j < row.Count; j++)
                {
                    int node = _indices[offset + j];
                    float share = _weights[offset + j] * InverseMass(node) / row.Mass;
                    if (share == 0)
                        continue;
                    Vector3 totalFriction = _friction[node] + share * friction;
                    float length = totalFriction.Length();
                    if (length > .001f)
                        totalFriction *= .001f / length;
                    _velocities[node] += share * MathF.Max(0, inward) * row.Normal + (totalFriction - _friction[node]);
                    _friction[node] = totalFriction;
                    _loads[node] += share * MathF.Max(0, inward);
                }
            }
            if (!active)
                break;
            if (iteration == 11)
                return false;
        }
        for (int i = 0; i < particles.Length; i++)
        {
            if (_loads[i] == 0 && _friction[i] == Vector3.Zero)
                continue;
            Vector3 delta = _velocities[i] * WearableClothSession.TickHz - JoltPhysicsWorld.Vector(particles[i].velocity);
            Vector3 normalDelta = delta - _friction[i] * WearableClothSession.TickHz;
            _response[i] = new()
            {
                normal = PhysicsBatch.Vector(normalDelta.LengthSquared() > 0 ? Vector3.Normalize(normalDelta) : Vector3.Zero),
                velocity_delta = PhysicsBatch.Vector(delta),
                friction_velocity_delta = PhysicsBatch.Vector(_friction[i] * WearableClothSession.TickHz),
                load = _loads[i],
            };
            HasResponse = true;
        }
        return true;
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

    private void AddWitness(WearableClothTriangle face, Vector3 weights, float depth, Vector3 normal, Vector3 supportMotion, float load, ulong support, float separation = 0)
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
            _rows[_rowCount++] = new(count, normal, supportMotion, depth, effectiveMass, load, support, separation);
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
