using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class SupportPolygons
{
    /// <summary>Element ids are leaf * <see cref="FaceStride"/> + face.</summary>
    internal const int FaceStride = CapsuleFeatureTopology.MaximumFaces;

    /// <summary>Builds each admitted leaf face with edges and an outward normal from its common installed operator.</summary>
    internal static void Polygons(StaticHandle owner, CapsuleFeaturePolyhedron leaf, SupportPolygonPool pool,
        List<SupportPolygon> output, bool footprint = false)
    {
        for (int face = 0; face < leaf.Faces.Length; face++)
        {
            int[] indices = leaf.Faces[face];
            SupportPolygon polygon = pool.Rent();
            polygon.Begin(owner, leaf.LeafId * FaceStride + leaf.FaceId(face), indices.Length);
            polygon.BeginSource(leaf.SourceMap);
            for (int i = 0; i < indices.Length; i++)
            {
                polygon.SetSource(i, leaf.LocalVertices[indices[i]]);
                polygon.Set(i, footprint ? leaf.FootprintVertex(indices[i]) : leaf.Vertices[indices[i]],
                    leaf.EdgeDirection(indices[i], indices[(i + 1) % indices.Length], footprint));
            }
            // Derive the normal from the source edges so rounding the world vertices independently cannot change it.
            polygon.Finish(footprint ? FeaturePoint.Cross(leaf.EdgeDirection(indices[0], indices[1], true),
                leaf.EdgeDirection(indices[0], indices[2], true), exactZeroProducts: true) : leaf.Normals[face]);
            output.Add(polygon);
        }
    }

}
