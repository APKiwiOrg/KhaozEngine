using System;
using System.Numerics;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class ClothFaceTree
{
    internal readonly record struct Branch(int First, int Count, int Left, int Right);

    private readonly WearableClothTriangle[] _faces;
    private readonly int[] _order;
    private readonly Branch[] _branches;
    private readonly Bounds[] _bounds;
    private readonly Bounds[] _faceBounds;
    private int _used;

    internal ClothFaceTree(WearableClothTriangle[] faces, ReadOnlySpan<Vector3> reference)
    {
        _faces = faces;
        _order = new int[faces.Length];
        _branches = new Branch[2 * faces.Length];
        _bounds = new Bounds[_branches.Length];
        _faceBounds = new Bounds[faces.Length];
        var centers = new Vector3[faces.Length];
        for (int i = 0; i < faces.Length; i++)
        {
            _order[i] = i;
            Triangle face = Read(reference, faces[i]);
            centers[i] = (face.A + face.B + face.C) / 3;
        }
        Build(0, faces.Length, centers);
    }

    internal ref readonly Branch At(int index) => ref _branches[index];
    internal ref readonly Bounds BranchBounds(int index) => ref _bounds[index];
    internal ref readonly Bounds FaceBounds(int face) => ref _faceBounds[face];
    internal int FaceAt(int index) => _order[index];

    internal void Refit(ReadOnlySpan<Vector3> opening, ReadOnlySpan<Vector3> closing)
    {
        for (int i = 0; i < _faces.Length; i++)
            _faceBounds[i] = Sweep(Read(opening, _faces[i]), Read(closing, _faces[i]));

        for (int i = _used - 1; i >= 0; i--)
        {
            ref readonly Branch branch = ref _branches[i];
            if (branch.Count == 0)
            {
                _bounds[i] = Union(_bounds[branch.Left], _bounds[branch.Right]);
                continue;
            }

            Bounds bound = _faceBounds[_order[branch.First]];
            for (int j = 1; j < branch.Count; j++)
                bound = Union(bound, _faceBounds[_order[branch.First + j]]);
            _bounds[i] = bound;
        }
    }

    private int Build(int first, int count, Vector3[] centers)
    {
        int index = _used++;
        if (count <= 4)
        {
            _branches[index] = new(first, count, 0, 0);
            return index;
        }

        Vector3 firstCenter = centers[_order[first]];
        Vector3 min = firstCenter, max = firstCenter;
        for (int i = 1; i < count; i++)
        {
            Vector3 center = centers[_order[first + i]];
            min = Vector3.Min(min, center);
            max = Vector3.Max(max, center);
        }
        Vector3 extent = max - min;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        Array.Sort(_order, first, count, System.Collections.Generic.Comparer<int>.Create((a, b) =>
            centers[a][axis].CompareTo(centers[b][axis])));

        int half = count / 2;
        int left = Build(first, half, centers);
        int right = Build(first + half, count - half, centers);
        _branches[index] = new(0, 0, left, right);
        return index;
    }

    private static Bounds Union(in Bounds a, in Bounds b) => new(Vector3.Min(a.Min, b.Min), Vector3.Max(a.Max, b.Max));
}
