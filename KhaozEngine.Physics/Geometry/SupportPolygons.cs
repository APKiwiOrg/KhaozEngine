using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class SupportPolygons
{
    internal const int FaceStride = CapsuleFeatureTopology.MaximumFaces;

    internal static int ElementId(int leaf, int face) => leaf * FaceStride + face;

    /// <summary>Every face of an admitted leaf, with edges and the outward normal from the leaf's common
    /// installed operator rather than from independently rounded world vertices.</summary>
    internal static void Polygons(StaticHandle owner, CapsuleFeaturePolyhedron leaf, SupportPolygonPool pool,
        List<SupportPolygon> output, bool footprint = false)
    {
        for (int face = 0; face < leaf.Faces.Length; face++)
        {
            int[] indices = leaf.Faces[face];
            SupportPolygon polygon = pool.Rent();
            polygon.Begin(owner, ElementId(leaf.LeafId, leaf.FaceId(face)), indices.Length);
            int authoredFace = leaf.AuthoredId(face);
            polygon.AuthoredElementId = authoredFace < 0 ? -1 : ElementId(leaf.LeafId, authoredFace);
            polygon.BeginSource(leaf.SourceMap);
            for (int i = 0; i < indices.Length; i++)
            {
                polygon.SetSource(i, leaf.LocalVertices[indices[i]]);
                polygon.Set(i, footprint ? leaf.FootprintVertex(indices[i]) : leaf.Vertices[indices[i]],
                    leaf.EdgeDirection(indices[i], indices[(i + 1) % indices.Length], footprint));
            }
            polygon.Finish(footprint ? FeaturePoint.Cross(leaf.EdgeDirection(indices[0], indices[1], true),
                leaf.EdgeDirection(indices[0], indices[2], true), exactZeroProducts: true) : leaf.Normals[face]);
            output.Add(polygon);
        }
    }

}
