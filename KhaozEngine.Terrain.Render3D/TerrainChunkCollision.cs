using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Terrain
{
    /// <summary>Builds chunk-local physics meshes from surface triangles, excluding render skirts.</summary>
    public static class TerrainChunkCollision
    {
        /// <summary>Build a static-collision triangle mesh for a meshed chunk. The vertices are the chunk's
        /// CHUNK-LOCAL surface positions (absolute Y) and the indices are its surface triangles (skirts excluded).
        /// Register it at the chunk's region origin (<c>Pose.At(new Vector3(region.OriginX, 0, region.OriginZ))</c>,
        /// which is what <see cref="ChunkTerrainCollision.Add"/> does), NOT at <see cref="Pose.Identity"/>: the
        /// vertices no longer carry their world position. Returns <c>null</c> when the chunk has no surface
        /// triangles (an empty chunk), so the caller can skip registration.</summary>
        public static TriangleMeshShape? Build(TerrainChunkMesh chunk)
        {
            if (chunk is null) throw new ArgumentNullException(nameof(chunk));
            return Build(chunk.Mesh, chunk.SurfaceVertexCount);
        }

        /// <summary>Build a static-collision triangle mesh from a raw chunk <see cref="GltfMesh"/> and the count of
        /// leading surface vertices. The vertices are taken verbatim, so they are in whatever space the mesh is in
        /// (chunk-local for a <see cref="TerrainChunkBuilder"/> chunk) and the caller's pose supplies the placement.
        /// <para>Skirts are the appended vertices at or beyond <paramref name="surfaceVertexCount"/>. A triangle
        /// whose three indices are all below the surface count is kept, and any triangle touching a skirt vertex
        /// is dropped. Returns <c>null</c> when no surface triangle survives.</para></summary>
        public static TriangleMeshShape? Build(GltfMesh mesh, int surfaceVertexCount)
        {
            if (mesh is null) throw new ArgumentNullException(nameof(mesh));
            if (surfaceVertexCount < 0) throw new ArgumentOutOfRangeException(nameof(surfaceVertexCount));

            ModelVertex[] verts = mesh.Vertices;
            uint[] indices = mesh.Indices32;

            int surfaceCount = Math.Min(surfaceVertexCount, verts.Length);
            var surfaceVerts = new Vector3[surfaceCount];
            for (int i = 0; i < surfaceCount; i++) surfaceVerts[i] = verts[i].Position;

            // Count surviving surface triangles first so we can size the index array exactly (no List growth).
            int surviving = 0;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                if (indices[t] < surfaceCount && indices[t + 1] < surfaceCount && indices[t + 2] < surfaceCount)
                    surviving++;
            }
            if (surviving == 0) return null;

            var surfaceIndices = new int[surviving * 3];
            int w = 0;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                uint a = indices[t], b = indices[t + 1], c = indices[t + 2];
                if (a < surfaceCount && b < surfaceCount && c < surfaceCount)
                {
                    // Flip the render winding so the engine collision front points up.
                    surfaceIndices[w++] = (int)a;
                    surfaceIndices[w++] = (int)c;
                    surfaceIndices[w++] = (int)b;
                }
            }

            return new TriangleMeshShape(surfaceVerts, surfaceIndices);
        }
    }
}
