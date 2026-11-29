using System;
using System.Numerics;
using static KhaozEngine.Physics.Jolt.ClothSweptGeometry;

namespace KhaozEngine.Physics.Jolt;

internal static class ClothFacetContact
{
    private static ReadOnlySpan<int> BoxIndices =>
        [0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6,
         0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5];

    internal static bool TryClosest(in Triangle cloth, in WearableClothSupport shape, float reach,
        ref int work, out float gap, out Vector3 normal, out Vector3 weights, out Vector3 point)
    {
        normal = weights = point = default;
        gap = float.PositiveInfinity;
        int facets = !shape.Mesh.IsDefaultOrEmpty ? shape.Mesh.Length :
            shape.HullFaces.IsDefaultOrEmpty ? 12 : shape.HullFaces.Length;
        if (work < facets)
            return false;
        work -= facets;
        var margin = new Vector3(reach);
        var bounds = new Bounds(cloth.Min - margin, cloth.Max + margin);
        float best = float.PositiveInfinity;
        Vector3 closest = default;
        for (int i = 0; i < facets; i++)
        {
            Triangle local = Facet(shape, i);
            Triangle other = new(Transform(local.A, shape.Pose), Transform(local.B, shape.Pose), Transform(local.C, shape.Pose));
            if (!bounds.Overlaps(new Bounds(other.Min, other.Max)))
                continue;
            for (int edge = 0; edge < 3; edge++)
            {
                float square = SegmentTriangle(cloth[edge], cloth[(edge + 1) % 3], other, out var onCloth, out var onShape);
                if (square < best)
                {
                    best = square;
                    closest = onCloth;
                    point = onShape;
                    normal = other.Normal;
                }
                square = SegmentTriangle(other[edge], other[(edge + 1) % 3], cloth, out onShape, out onCloth);
                if (square < best)
                {
                    best = square;
                    closest = onCloth;
                    point = onShape;
                    normal = other.Normal;
                }
            }
        }
        if (best <= reach * reach)
        {
            gap = MathF.Sqrt(best);
            if (gap > 0)
                normal = (closest - point) / gap;
            else if (normal.LengthSquared() > 0)
            {
                normal = Vector3.Normalize(normal);
                if (Vector3.Dot(cloth.A + cloth.B + cloth.C - 3 * point, normal) < 0)
                    normal = -normal;
            }
            weights = Barycentric(cloth, closest);
        }
        return true;
    }

    private static Triangle Facet(in WearableClothSupport shape, int index)
    {
        if (!shape.Mesh.IsDefaultOrEmpty)
            return shape.Mesh[index];
        if (!shape.HullFaces.IsDefaultOrEmpty)
            return Read(shape.HullVertices.AsSpan(), shape.HullFaces[index]);
        int offset = index * 3;
        return new(Vertex(shape, BoxIndices[offset]), Vertex(shape, BoxIndices[offset + 1]), Vertex(shape, BoxIndices[offset + 2]));
    }
}
