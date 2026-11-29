using System;
using System.Numerics;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class ClothVisibleSurfaceOracle
{
    private const int MaxVertices = 4096;
    private const int MaxFaces = 8192;
    private const int MaxSupports = 64;
    private const int MaxBroadVisits = 4096;
    private const int MaxNarrowCandidates = 512;
    private const int SubdivisionBudget = 4096;

    private readonly WearableClothBind _bind;
    private readonly Vector3[] _normals;
    private readonly Vector3[] _proxies;
    private readonly Vector3[] _stagedProxies;
    private ClothFaceTree? _visibleTree;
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
        _proxies = new Vector3[bind.Nodes.Length];
        _stagedProxies = new Vector3[bind.Nodes.Length];
    }

    internal WearableClothSurface Surface { get; private set; }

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
        foreach (var detail in bind.Detail)
            if ((uint)detail.Vertex >= vertices || (uint)detail.Face >= bind.Faces.Length ||
                !Finite(detail.Weights) || !float.IsFinite(detail.SignedOffset))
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
            pose.Supports.Length > MaxSupports)
            return false;
        foreach (Vector3 node in pose.Skin.Span)
            if (!Finite(node))
                return false;
        foreach (Vector3 vertex in pose.Fallback.Span)
            if (!Finite(vertex))
                return false;
        foreach (var support in pose.Supports.Span)
            if (!ValidSupport(support))
                return false;
        return true;
    }

    internal bool TryStage(in WearableClothFrame frame, ReadOnlySpan<Vector3> nodes, out WearableClothSurface candidate)
    {
        var pose = frame.Pose;
        _status = new(WearableClothRefusal.None, _bind.Source, pose.Epoch);
        _broad = _narrow = 0;
        _work = SubdivisionBudget;
        bool clear;
        if (nodes.Length != _bind.Nodes.Length || !(frame.ClothWeight is >= 0 and <= 1) || !Valid(pose) || !TryReconstruct(nodes, pose.Fallback.Span))
        {
            _status = _status with { Reason = WearableClothRefusal.InvalidInput };
            clear = false;
        }
        else
        {
            ReadOnlySpan<Vector3> fallback = pose.Fallback.Span;
            if (frame.ClothWeight < 1)
            {
                Span<Vector3> skin = _stagedProxies;
                pose.Skin.Span.CopyTo(skin);
                for (int i = 0; i < skin.Length; i++)
                    skin[i] = Vector3.Lerp(skin[i], nodes[i], frame.ClothWeight);
                for (int i = 0; i < _stage.Length; i++)
                    _stage[i] = Vector3.Lerp(fallback[i], _stage[i], frame.ClothWeight);
            }
            else
            {
                nodes.CopyTo(_stagedProxies);
            }
            clear = SupportsClear(pose.Supports.Span) && FoldsClear(_stagedProxies);
        }

        candidate = new(checked(Surface.Generation + 1), _hasSurface ? _current : _stage, _stage,
            _status with { BroadVisits = _broad, NarrowCandidates = _narrow });
        return clear;
    }

    internal void Accept(in WearableClothSurface candidate, ReadOnlySpan<WearableClothSupport> supports)
    {
        if (candidate.Refusal != WearableClothRefusal.None)
            throw new ArgumentException("A refused cloth surface cannot be published.", nameof(candidate));
        (_previous, _current, _stage) = (_current, _stage, _previous);
        if (!_hasSurface)
            _current.CopyTo(_previous, 0);
        Surface = candidate with { Previous = _previous, Current = _current };
        _stagedProxies.CopyTo(_proxies, 0);
        supports.CopyTo(_supports);
        _supportCount = supports.Length;
        _hasSurface = true;
    }

    private bool TryReconstruct(ReadOnlySpan<Vector3> nodes, ReadOnlySpan<Vector3> fallback)
    {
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

    private bool SupportsClear(ReadOnlySpan<WearableClothSupport> supports)
    {
        if (_hasSurface && _supportCount != supports.Length)
            return Refuse(WearableClothRefusal.InvalidInput);
        if (supports.IsEmpty)
            return true;

        var faces = _bind.VisibleFaces.Length == 0 ? _bind.Faces : _bind.VisibleFaces;
        var tree = _visibleTree ??= new(faces, _stage);
        ReadOnlySpan<Vector3> previous = _hasSurface ? _current : _stage;
        tree.Refit(previous, _stage);
        Span<int> stack = stackalloc int[32];
        for (int i = 0; i < supports.Length; i++)
        {
            var close = supports[i];
            var open = _hasSurface ? _supports[i] : close;
            if (!SameGeometry(open, close))
                return Refuse(WearableClothRefusal.InvalidInput);
            Bounds moving = Sweep(open, close);

            int count = 1;
            stack[0] = 0;
            while (count > 0)
            {
                int index = stack[--count];
                if (++_broad > MaxBroadVisits)
                    return Refuse(WearableClothRefusal.WorkLimit);
                if (!moving.Overlaps(tree.BranchBounds(index)))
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
                    if (!moving.Overlaps(tree.FaceBounds(face)))
                        continue;
                    if (++_narrow > MaxNarrowCandidates)
                        return Refuse(WearableClothRefusal.WorkLimit);
                    if (!SupportClear(Read(previous, faces[face]), Read(_stage, faces[face]), open, close,
                        ref _work, out float distance, out float fraction))
                        return Refuse(_work == 0 ? WearableClothRefusal.WorkLimit : WearableClothRefusal.VisibleSupport,
                            new(face, -1, close.Body, distance, fraction));
                }
            }
        }
        return true;
    }

    private bool FoldsClear(ReadOnlySpan<Vector3> positions)
    {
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
            if (++_broad > MaxBroadVisits)
                return Refuse(WearableClothRefusal.WorkLimit);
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
            if (++_narrow > MaxNarrowCandidates)
                return Refuse(WearableClothRefusal.WorkLimit);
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

    private static bool SameGeometry(in WearableClothSupport a, in WearableClothSupport b) =>
        a.Body == b.Body && a.Radius == b.Radius && a.Extents == b.Extents &&
        a.HullVertices.Equals(b.HullVertices) && a.HullFaces.Equals(b.HullFaces);

    private static bool ValidSupport(in WearableClothSupport support)
    {
        if (!Finite(support.Pose.Position) || !(MathF.Abs(support.Pose.Orientation.LengthSquared() - 1) < 1e-5f) ||
            !Finite(support.Extents) || !float.IsFinite(support.Radius) || support.Radius < 0)
            return false;
        if (support.Radius > 0)
            return support.HullVertices.IsEmpty && support.HullFaces.IsEmpty;
        if (support.HullVertices.IsEmpty)
            return support.Extents.X > 0 && support.Extents.Y > 0 && support.Extents.Z > 0 && support.HullFaces.IsEmpty;
        if (support.HullVertices.Length is < 4 or > 64 || support.HullFaces.Length is < 4 or > 128)
            return false;
        foreach (Vector3 point in support.HullVertices.Span)
            if (!Finite(point))
                return false;
        foreach (var face in support.HullFaces.Span)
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
