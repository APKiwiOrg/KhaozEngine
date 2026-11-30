using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class ClothVisibleSurfaceOracle
{
    private const int MaxVertices = 4096;
    private const int MaxFaces = 8192;
    private const int MaxSupports = ClothSupportContacts.MaxSupports;
    internal const int MaxBroadVisits = 4096;
    internal const int MaxNarrowCandidates = 512;
    private const int SubdivisionBudget = 4096;

    private readonly WearableClothBind _bind;
    private readonly Vector3[] _normals;
    private readonly Vector3[] _skinNormals;
    private readonly Vector3[] _proxies;
    private readonly Vector3[] _stagedProxies;
    private readonly Vector3[] _fitSource;
    private Vector3[]? _rawVisible;
    private Vector3[]? _attemptedMaterial;
    private bool _hasAttempted;
    private readonly ClothContactFit _fit;
    private readonly ClothSupportContacts _contacts;
    private ClothFaceTree? _foldTree;
    private readonly WearableClothSupport[] _supports = new WearableClothSupport[MaxSupports];
    private Vector3[] _stage;
    private Vector3[] _current;
    private Vector3[] _previous;
    private int _supportCount;
    private bool _hasSurface;
    private int _broad, _narrow, _work;
    private WearableClothStatus _status;

    internal ClothVisibleSurfaceOracle(in WearableClothBind bind)
    {
        _bind = bind;
        int vertices = bind.VisibleFaces.Length == 0 ? bind.Nodes.Length : VertexCount(bind);
        _stage = new Vector3[vertices];
        _current = new Vector3[vertices];
        _previous = new Vector3[vertices];
        _normals = new Vector3[bind.Nodes.Length];
        _skinNormals = new Vector3[bind.Nodes.Length];
        _proxies = new Vector3[bind.Nodes.Length];
        _stagedProxies = new Vector3[bind.Nodes.Length];
        _fitSource = new Vector3[bind.Nodes.Length];
        _fit = new ClothContactFit(bind, vertices);
        _contacts = new(bind.VisibleFaces.Length == 0 ? bind.Faces : bind.VisibleFaces);
    }

    internal WearableClothSurface Surface { get; private set; }
    internal ReadOnlySpan<Vector3> PublishedProxy => _hasSurface ? _proxies : default;
    internal ReadOnlySpan<Vector3> StagedVertices => _hasSurface ? _current : _stage;
    internal ReadOnlySpan<Vector3> OpeningVisible => _hasSurface ? _current : default;
    internal ReadOnlySpan<Vector3> RawVisible => _rawVisible;
    internal ClothContactFit.Witness[] CaptureWitnesses() => _fit.CaptureWitnesses();
    internal bool HasResponse => _fit.HasResponse;
    internal ReadOnlySpan<khaoz_cloth_face_response> ContactResponse => _fit.Response;
    internal ReadOnlySpan<Vector3> AttemptedMaterial => _hasAttempted ? _attemptedMaterial : default;

    internal static bool Valid(in WearableClothBind bind)
    {
        if (bind.Nodes is not { Length: >= 3 and <= MaxVertices } ||
            bind.Faces is not { Length: > 0 and <= MaxFaces } ||
            bind.VisibleFaces is not { Length: <= MaxFaces } || bind.Detail is not { Length: <= MaxVertices } ||
            bind.Edges is null || bind.Bends is null)
            return false;

        int vertices = bind.VisibleFaces.Length == 0 ? bind.Nodes.Length : VertexCount(bind);
        if (vertices is < 3 or > MaxVertices)
            return false;
        foreach (var face in bind.Faces)
            if (!ValidFace(face, bind.Nodes.Length))
                return false;
        foreach (var face in bind.VisibleFaces)
            if (!ValidFace(face, vertices))
                return false;
        foreach (var edge in bind.Edges)
            if ((uint)edge.A >= bind.Nodes.Length || (uint)edge.B >= bind.Nodes.Length ||
                !(edge.RestLength > 0) || !float.IsFinite(edge.RestLength))
                return false;
        foreach (var detail in bind.Detail)
            if ((uint)detail.Vertex >= vertices || (uint)detail.Face >= bind.Faces.Length ||
                !Finite(detail.Weights) || !float.IsFinite(detail.SignedOffset))
                return false;
        foreach (var face in bind.Material.AsSpan())
            if (!face.Valid(vertices))
                return false;
        return true;
    }

    private static int VertexCount(in WearableClothBind bind)
    {
        int max = -1;
        foreach (var face in bind.VisibleFaces)
            max = Math.Max(max, Math.Max(face.A, Math.Max(face.B, face.C)));
        foreach (var detail in bind.Detail)
            max = Math.Max(max, detail.Vertex);
        return max == int.MaxValue ? int.MaxValue : max + 1;
    }

    internal bool Valid(in WearableClothPose pose)
    {
        if (pose.Skin.Length != _bind.Nodes.Length || pose.Fallback.Length != _stage.Length ||
            pose.Supports.Length > MaxSupports ||
            (!pose.FallbackProxy.IsEmpty && pose.FallbackProxy.Length != _bind.Nodes.Length))
            return false;
        foreach (Vector3 node in pose.Skin.Span)
            if (!Finite(node))
                return false;
        foreach (Vector3 vertex in pose.Fallback.Span)
            if (!Finite(vertex))
                return false;
        foreach (Vector3 node in pose.FallbackProxy.Span)
            if (!Finite(node))
                return false;
        foreach (var support in pose.Supports.Span)
            if (!ValidSupport(support))
                return false;
        return true;
    }

    internal bool TryStage(in WearableClothFrame frame, ReadOnlySpan<Vector3> nodes, out WearableClothSurface candidate)
    {
        _broad = _narrow = 0;
        _work = SubdivisionBudget;
        return TryStageContinuing(frame, nodes, out candidate);
    }

    internal bool TryStageContinuing(in WearableClothFrame frame, ReadOnlySpan<Vector3> nodes, out WearableClothSurface candidate)
    {
        if (!TryStageRemaining(frame, nodes, out candidate, reach: 0, complete: false))
            return false;
        return CheckFinalState(frame.Pose.Skin.Span, ref candidate);
    }

    private bool CheckFinalState(ReadOnlySpan<Vector3> skin, ref WearableClothSurface candidate)
    {
        var failure = Bounded(_stagedProxies, skin, out var witness);
        if (failure == WearableClothFitFailure.None)
            return true;
        candidate = candidate with { Status = candidate.Status with
        {
            FitFailure = failure,
            GateWitness = witness,
            Reason = failure == WearableClothFitFailure.SkinConstraint ?
                WearableClothRefusal.SkinConstraint : WearableClothRefusal.ExcessStrain,
        } };
        return false;
    }

    private bool TryStageRemaining(in WearableClothFrame frame, ReadOnlySpan<Vector3> nodes,
        out WearableClothSurface candidate, float reach, bool complete)
    {
        var pose = frame.Pose;
        _status = new(WearableClothRefusal.None, _bind.Source, pose.Epoch);
        bool clear;
        if (pose.SceneOverflow)
        {
            _status = _status with { Reason = WearableClothRefusal.WorkLimit };
            clear = false;
        }
        else if (nodes.Length != _bind.Nodes.Length || !(frame.ClothWeight is >= 0 and <= 1) || !Valid(pose) ||
            (frame.ClothWeight != 0 && !TryReconstruct(nodes, pose.Fallback.Span)))
        {
            _status = _status with { Reason = WearableClothRefusal.InvalidInput };
            clear = false;
        }
        else
        {
            ReadOnlySpan<Vector3> fallback = pose.Fallback.Span;
            ReadOnlySpan<Vector3> fallbackProxy = pose.FallbackProxy.IsEmpty ? pose.Skin.Span : pose.FallbackProxy.Span;
            if (frame.ClothWeight == 0)
            {
#if KHAOZ_MANAGED_COST_PROBES
                using var phase = ClothPhaseTrace.Enter(ClothPhase.Surface);
#endif
                fallbackProxy.CopyTo(_stagedProxies);
                fallback.CopyTo(_stage);
            }
            else if (frame.ClothWeight < 1)
            {
#if KHAOZ_MANAGED_COST_PROBES
                using var phase = ClothPhaseTrace.Enter(ClothPhase.Surface);
#endif
                for (int i = 0; i < _stagedProxies.Length; i++)
                    _stagedProxies[i] = Vector3.Lerp(fallbackProxy[i], nodes[i], frame.ClothWeight);
                for (int i = 0; i < _stage.Length; i++)
                    _stage[i] = Vector3.Lerp(fallback[i], _stage[i], frame.ClothWeight);
            }
            else
            {
                nodes.CopyTo(_stagedProxies);
            }
            clear = PinsClear(pose.Skin.Span) && SupportsClear(pose.Supports.Span, reach, complete) &&
                FoldsClear(_stagedProxies);
        }

        candidate = new(checked(Surface.Generation + 1), _hasSurface ? _current : _stage, _stage,
            _status with { BroadVisits = _broad, NarrowCandidates = _narrow });
        return clear;
    }

    internal bool TryFit(in WearableClothFrame frame, Span<Vector3> nodes, out WearableClothSurface candidate,
        out WearableClothStatus raw, bool captureRaw = false, ReadOnlySpan<khaoz_cloth_vertex> particles = default)
    {
        _fit.ClearResponse();
        _broad = _narrow = 0;
        _work = SubdivisionBudget;
        float reach = particles.IsEmpty ? ClothContactFit.Clearance : _bind.HalfThickness + ClothContactFit.Clearance;
        bool clear = TryStageRemaining(frame, nodes, out candidate, reach, complete: true);
        raw = candidate.Status;
        if (captureRaw)
        {
            _hasAttempted = false;
            if (!clear)
                _stage.CopyTo(_rawVisible ??= new Vector3[_stage.Length], 0);
        }
        if (clear)
            return CheckFinalState(frame.Pose.Skin.Span, ref candidate) && FinishVelocity(particles, ref candidate);
        if (raw.Reason != WearableClothRefusal.VisibleSupport || frame.ClothWeight != 1)
            return false;

        nodes.CopyTo(_fitSource);
        if (!captureRaw)
            _stage.CopyTo(_rawVisible ??= new Vector3[_stage.Length], 0);
        if (captureRaw)
            _attemptedMaterial ??= new Vector3[nodes.Length];
        int edgeBudget = 32768;
        for (int pass = 0; pass < ClothContactFit.MaxFitPasses; pass++)
        {
            bool projected;
            WearableClothFitFailure failure;
#if KHAOZ_MANAGED_COST_PROBES
            using (ClothPhaseTrace.Enter(ClothPhase.Contact))
#endif
                projected = _fit.TryProject(_stage, OpeningVisible, _contacts, frame.Pose, _fitSource, nodes,
                    ref _work, ref edgeBudget, out failure);
            if (captureRaw)
            {
                nodes.CopyTo(_attemptedMaterial);
                _hasAttempted = true;
            }
            if (!projected)
                return Restore(nodes, raw, failure, out candidate);

            if (!SkinClear(nodes, frame.Pose.Skin.Span))
                return Restore(nodes, raw, WearableClothFitFailure.SkinConstraint, out candidate);
            clear = TryStageRemaining(frame, nodes, out candidate, reach, complete: true);
            if (candidate.Refusal == WearableClothRefusal.WorkLimit)
                return Restore(nodes, raw, WearableClothFitFailure.WorkLimit, out candidate);
            if (clear)
            {
                if (!CheckFinalState(frame.Pose.Skin.Span, ref candidate))
                    return Restore(nodes, raw with { GateWitness = candidate.Status.GateWitness },
                        candidate.Status.FitFailure, out candidate);
                if (FinishVelocity(particles, ref candidate))
                    return true;
                return Restore(nodes, raw, WearableClothFitFailure.WorkLimit, out candidate);
            }
            if (candidate.Refusal != WearableClothRefusal.VisibleSupport)
                break;
        }
        return Restore(nodes, raw, WearableClothFitFailure.UnresolvedSurface, out candidate);
    }

    private WearableClothFitFailure Bounded(ReadOnlySpan<Vector3> nodes, ReadOnlySpan<Vector3> skin,
        out WearableClothGateWitness? witness)
    {
#if KHAOZ_MANAGED_COST_PROBES
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Contact);
#endif
        if (!SkinClear(nodes, skin))
        {
            witness = new(WearableClothGate.Skin, -1);
            return WearableClothFitFailure.SkinConstraint;
        }
        int proxy = _fit.FirstExcessStrain(nodes);
        if (proxy >= 0)
        {
            witness = new(WearableClothGate.ProxyStrain, proxy);
            return WearableClothFitFailure.ExcessStrain;
        }
        var material = _bind.Material.AsSpan();
        for (int i = 0; i < material.Length; i++)
            if (!material[i].KeepsStrain(_stage))
            {
                witness = new(WearableClothGate.VisibleMaterialStrain, i);
                return WearableClothFitFailure.ExcessStrain;
            }

        witness = null;
        return WearableClothFitFailure.None;
    }

    private bool FinishVelocity(ReadOnlySpan<khaoz_cloth_vertex> particles, ref WearableClothSurface candidate)
    {
#if KHAOZ_MANAGED_COST_PROBES
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Contact);
#endif
        if (particles.IsEmpty)
            return true;
        bool ok = _fit.SolveVelocity(_stage, OpeningVisible, _contacts, particles, ref _work);
        candidate = candidate with { Status = candidate.Status with { BroadVisits = _broad, NarrowCandidates = _narrow,
            Reason = ok ? WearableClothRefusal.None : WearableClothRefusal.WorkLimit } };
        return ok;
    }

    private bool Restore(Span<Vector3> nodes, WearableClothStatus raw,
        WearableClothFitFailure failure, out WearableClothSurface candidate)
    {
        RestoreRawEndpoint(nodes);
        candidate = new(checked(Surface.Generation + 1), _hasSurface ? _current : _stage, _stage,
            raw with
            {
                Reason = failure switch
                {
                    WearableClothFitFailure.WorkLimit => WearableClothRefusal.WorkLimit,
                    WearableClothFitFailure.SkinConstraint => WearableClothRefusal.SkinConstraint,
                    _ => raw.Reason,
                },
                FitFailure = failure,
                BroadVisits = _broad,
                NarrowCandidates = _narrow,
            });
        return false;
    }

    internal void RestoreRawEndpoint(Span<Vector3> nodes)
    {
        _fitSource.CopyTo(nodes);
        _fitSource.CopyTo(_stagedProxies, 0);
        _rawVisible!.CopyTo(_stage, 0);
    }

    internal bool CanTranslate(Vector3 delta)
    {
        for (int i = 0; i < _current.Length; i++)
            if (!Finite(_current[i] + delta) || !Finite(_previous[i] + delta))
                return false;
        for (int i = 0; i < _proxies.Length; i++)
            if (!Finite(_proxies[i] + delta))
                return false;
        for (int i = 0; i < _supportCount; i++)
            if (!Finite(_supports[i].Pose.Position + delta))
                return false;
        return true;
    }

    internal void TranslateHistory(Vector3 delta)
    {
        for (int i = 0; i < _current.Length; i++)
        {
            _current[i] += delta;
            _previous[i] += delta;
        }
        for (int i = 0; i < _proxies.Length; i++)
            _proxies[i] += delta;
        for (int i = 0; i < _supportCount; i++)
        {
            var support = _supports[i];
            _supports[i] = support with { Pose = support.Pose with { Position = support.Pose.Position + delta } };
        }
    }

    internal void ForgetOpening() => _hasSurface = false;

    internal void OpenFrom(ClothVisibleSurfaceOracle endpoint)
    {
        endpoint._current.CopyTo(_current, 0);
        endpoint._proxies.CopyTo(_proxies, 0);
        endpoint._supports.AsSpan(0, endpoint._supportCount).CopyTo(_supports);
        _supportCount = endpoint._supportCount;
        _hasSurface = endpoint._hasSurface;
    }

    internal void TrackRefusedEndpoint(ReadOnlySpan<WearableClothSupport> supports) => Track(supports);

    internal void Accept(in WearableClothSurface candidate, ReadOnlySpan<WearableClothSupport> supports)
    {
        if (candidate.Refusal != WearableClothRefusal.None)
            throw new ArgumentException("A refused cloth surface cannot be published.", nameof(candidate));
        Track(supports);
        Surface = candidate with { Previous = _previous, Current = _current };
    }

    private void Track(ReadOnlySpan<WearableClothSupport> supports)
    {
        (_previous, _current, _stage) = (_current, _stage, _previous);
        if (!_hasSurface)
            _current.CopyTo(_previous, 0);
        _stagedProxies.CopyTo(_proxies, 0);
        supports.CopyTo(_supports);
        _supportCount = supports.Length;
        _hasSurface = true;
    }

    private bool TryReconstruct(ReadOnlySpan<Vector3> nodes, ReadOnlySpan<Vector3> fallback)
    {
#if KHAOZ_MANAGED_COST_PROBES
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Surface);
#endif
        foreach (Vector3 node in nodes)
            if (!Finite(node))
                return false;
        if (_bind.Detail.Length == 0 && nodes.Length == _stage.Length)
        {
            nodes.CopyTo(_stage);
            return true;
        }

        fallback.CopyTo(_stage);
        Array.Clear(_normals);
        foreach (var face in _bind.Faces)
        {
            Vector3 normal = Read(nodes, face).Normal;
            if (!Finite(normal) || normal == Vector3.Zero)
                return false;
            _normals[face.A] += normal;
            _normals[face.B] += normal;
            _normals[face.C] += normal;
        }

        for (int i = 0; i < _normals.Length; i++)
            _normals[i] = Unit(_normals[i], Vector3.Zero);
        foreach (var detail in _bind.Detail)
        {
            var face = _bind.Faces[detail.Face];
            Vector3 point = Blend(nodes, face, detail.Weights);
            Vector3 normal = Unit(Blend(_normals, face, detail.Weights), Unit(Read(nodes, face).Normal, Vector3.Zero));
            _stage[detail.Vertex] = point + detail.SignedOffset * normal;
            if (!Finite(_stage[detail.Vertex]))
                return false;
        }
        return true;
    }

    private bool SkinClear(ReadOnlySpan<Vector3> material, ReadOnlySpan<Vector3> skin)
    {
        Array.Clear(_skinNormals);
        foreach (var face in _bind.Faces)
        {
            Vector3 normal = Unit(Read(skin, face).Normal, Vector3.Zero);
            _skinNormals[face.A] += normal;
            _skinNormals[face.B] += normal;
            _skinNormals[face.C] += normal;
        }

        for (int i = 0; i < material.Length; i++)
        {
            var bound = _bind.Nodes[i];
            float distance = bound.MaxDistance == 0 ? .0005f : bound.MaxDistance + Roundoff;
            if (Vector3.DistanceSquared(material[i], skin[i]) > distance * distance)
                return false;
            if (bound.BackstopRadius <= 0 || bound.BackstopDistance >= bound.MaxDistance)
                continue;
            Vector3 normal = Unit(_skinNormals[i], Vector3.Zero);
            Vector3 center = skin[i] - (bound.BackstopDistance + bound.BackstopRadius) * normal;
            if (Vector3.Distance(material[i], center) + Roundoff < bound.BackstopRadius)
                return false;
        }
        return true;
    }

    private bool PinsClear(ReadOnlySpan<Vector3> targets)
    {
        for (int i = 0; i < _stagedProxies.Length; i++)
            if (_bind.Nodes[i].MaxDistance == 0 &&
                Vector3.DistanceSquared(_stagedProxies[i], targets[i]) > .0005f * .0005f)
                return Refuse(WearableClothRefusal.InvalidInput);
        return true;
    }

    private bool SupportsClear(ReadOnlySpan<WearableClothSupport> supports, float reach, bool complete)
    {
#if KHAOZ_MANAGED_COST_PROBES
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Contact);
#endif
        ReadOnlySpan<WearableClothSupport> tracked = _hasSurface ? _supports.AsSpan(0, _supportCount) : default;
        var gathered = _contacts.Gather(_hasSurface ? _current : _stage, _stage, supports, tracked, reach, complete,
            ref _broad, ref _narrow, ref _work);
        if (gathered != ClothGather.Complete)
            return Refuse(gathered == ClothGather.WorkLimit ? WearableClothRefusal.WorkLimit :
                WearableClothRefusal.InvalidInput);
        if (_contacts.Hits.IsEmpty)
            return true;
        var hit = _contacts.Hits[0];
        return Refuse(WearableClothRefusal.VisibleSupport,
            new(hit.Face, hit.Facet, _contacts.Closing(hit.Support).Body, hit.Distance, hit.Fraction));
    }

    private bool FoldsClear(ReadOnlySpan<Vector3> positions)
    {
#if KHAOZ_MANAGED_COST_PROBES
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Contact);
#endif
        var faces = _bind.Faces;
        var tree = _foldTree ??= new(faces, positions);
        ReadOnlySpan<Vector3> before = _hasSurface ? _proxies : positions;
        tree.Refit(before, positions);
        Span<(int Left, int Right)> stack = stackalloc (int, int)[64];
        int count = 1;
        stack[0] = (0, 0);
        while (count > 0)
        {
            var pair = stack[--count];
            if (_broad == MaxBroadVisits)
                return Refuse(WearableClothRefusal.WorkLimit);
            _broad++;
            if (!tree.BranchBounds(pair.Left).Overlaps(tree.BranchBounds(pair.Right)))
                continue;
            ref readonly var a = ref tree.At(pair.Left);
            ref readonly var b = ref tree.At(pair.Right);
            if (a.Count == 0 && pair.Left == pair.Right)
            {
                stack[count++] = (a.Right, a.Right);
                stack[count++] = (a.Left, a.Right);
                stack[count++] = (a.Left, a.Left);
            }
            else if (a.Count == 0)
            {
                stack[count++] = (a.Right, pair.Right);
                stack[count++] = (a.Left, pair.Right);
            }
            else if (b.Count == 0)
            {
                stack[count++] = (pair.Left, b.Right);
                stack[count++] = (pair.Left, b.Left);
            }
            else if (!FoldLeaves(tree, before, positions, a, b, pair.Left == pair.Right))
            {
                return false;
            }
        }
        return true;
    }

    private bool FoldLeaves(ClothFaceTree tree, ReadOnlySpan<Vector3> before, ReadOnlySpan<Vector3> positions,
        in ClothFaceTree.Branch a, in ClothFaceTree.Branch b, bool sameLeaf)
    {
        var faces = _bind.Faces;
        for (int i = a.First; i < a.First + a.Count; i++)
        for (int j = sameLeaf ? i + 1 : b.First; j < b.First + b.Count; j++)
        {
            int first = tree.FaceAt(i), second = tree.FaceAt(j);
            if (faces[first].Neighbors(faces[second]) || !tree.FaceBounds(first).Overlaps(tree.FaceBounds(second)))
                continue;
            if (_narrow == MaxNarrowCandidates)
                return Refuse(WearableClothRefusal.WorkLimit);
            _narrow++;
            if (!FoldClear(Read(before, faces[first]), Read(positions, faces[first]), Read(before, faces[second]),
                Read(positions, faces[second]), ref _work, out float distance, out float fraction))
                return Refuse(_work == 0 ? WearableClothRefusal.WorkLimit : WearableClothRefusal.VisibleFold,
                    new(first, second, 0, distance, fraction));
        }
        return true;
    }

    private bool Refuse(WearableClothRefusal reason, WearableClothWitness witness = default)
    {
        _status = _status with { Reason = reason, Witness = witness };
        return false;
    }

    private static bool ValidSupport(in WearableClothSupport support)
    {
        if (!Finite(support.Pose.Position) || !(MathF.Abs(support.Pose.Orientation.LengthSquared() - 1) < 1e-5f) ||
            !Finite(support.Extents) || !float.IsFinite(support.Radius) || support.Radius < 0)
            return false;
        if (!support.Mesh.IsDefaultOrEmpty)
            return support.Radius == 0 && support.HullVertices.IsDefaultOrEmpty && support.HullFaces.IsDefaultOrEmpty;
        if (support.Radius > 0)
            return support.HullVertices.IsDefaultOrEmpty && support.HullFaces.IsDefaultOrEmpty;
        if (support.HullVertices.IsDefaultOrEmpty)
            return support.Extents.X > 0 && support.Extents.Y > 0 && support.Extents.Z > 0 && support.HullFaces.IsDefaultOrEmpty;
        if (support.HullVertices.Length is < 4 or > 64 || support.HullFaces.Length is < 4 or > 128)
            return false;
        foreach (Vector3 point in support.HullVertices.AsSpan())
            if (!Finite(point))
                return false;
        foreach (var face in support.HullFaces.AsSpan())
            if (!ValidFace(face, support.HullVertices.Length))
                return false;
        return true;
    }

    private static bool ValidFace(WearableClothTriangle face, int vertices) =>
        (uint)face.A < vertices && (uint)face.B < vertices && (uint)face.C < vertices &&
        face.A != face.B && face.A != face.C && face.B != face.C;

    internal static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    private static Vector3 Unit(Vector3 v, Vector3 fallback)
    {
        float length = v.Length();
        return length > 0 && float.IsFinite(length) ? v / length : fallback;
    }

    private static Vector3 Blend(ReadOnlySpan<Vector3> input, WearableClothTriangle f, Vector3 w) =>
        w.X * input[f.A] + w.Y * input[f.B] + w.Z * input[f.C];
}
