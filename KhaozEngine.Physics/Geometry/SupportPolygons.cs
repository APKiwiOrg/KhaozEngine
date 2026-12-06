using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class SupportPolygons
{
    internal const int FaceStride = CapsuleFeatureTopology.MaximumFaces;

    internal static int ElementId(int leaf, int face) => face < 0 ? -1 : leaf * FaceStride + face;

    /// <summary>Every face of an admitted leaf, with edges and the outward normal from the leaf's common
    /// installed operator rather than from independently rounded world vertices.</summary>
    internal static void Polygons(StaticHandle owner, CapsuleFeaturePolyhedron leaf, SupportPolygonPool pool,
        List<SupportPolygon> output, bool footprint = false)
    {
        for (int face = 0; face < leaf.Faces.Length; face++)
        {
            SupportPolygon polygon = pool.Rent();
            WritePolygon(owner, leaf, face, polygon, footprint);
            output.Add(polygon);
        }
    }

    internal static void WritePolygon(StaticHandle owner, CapsuleFeaturePolyhedron leaf, int face,
        SupportPolygon polygon, bool footprint)
    {
        int[] indices = leaf.Faces[face];
        polygon.Begin(owner, ElementId(leaf.LeafId, leaf.FaceId(face)), indices.Length);
        int authoredFace = leaf.AuthoredId(face);
        polygon.AuthoredElementId = ElementId(leaf.LeafId, authoredFace);
        polygon.BeginSource(leaf.SourceMap);
        for (int i = 0; i < indices.Length; i++)
        {
            polygon.SetSource(i, leaf.LocalVertices[indices[i]]);
            polygon.Set(i, footprint ? leaf.FootprintVertex(indices[i]) : leaf.Vertices[indices[i]],
                leaf.EdgeDirection(indices[i], indices[(i + 1) % indices.Length], footprint));
        }
        polygon.Finish(footprint ? FeaturePoint.Cross(leaf.EdgeDirection(indices[0], indices[1], true),
            leaf.EdgeDirection(indices[0], indices[2], true), exactZeroProducts: true) : leaf.Normals[face]);
    }

}
