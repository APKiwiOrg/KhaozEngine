using System;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Terrain
{
    /// <summary>Registers and removes collision with the streamed terrain chunk.</summary>
    internal static class ChunkTerrainCollision
    {
        /// <summary>Installs the chunk surface at its region origin in the current physics frame.</summary>
        internal static bool Add(IPhysicsWorld physics, TerrainChunkMesh chunk, out StaticHandle handle)
        {
            if (physics is null) throw new ArgumentNullException(nameof(physics));
            if (chunk is null) throw new ArgumentNullException(nameof(chunk));

            TriangleMeshShape? mesh = TerrainChunkCollision.Build(chunk);
            if (mesh is null) { handle = default; return false; }

            // The region origin is ABSOLUTE, so it is reduced by the world's own origin: a rebased world speaks a
            // frame-local space, and a chunk streamed in after the rebase must land in it like everything else.
            TerrainChunkRegion region = chunk.Region;
            handle = physics.AddStatic(mesh, Pose.At(new Vector3(region.OriginX, 0f, region.OriginZ) - physics.Origin));
            return true;
        }

        /// <summary>Remove a chunk's terrain collision body if one was added (a valid handle). Safe to call for a
        /// chunk that registered no terrain body (<paramref name="hasHandle"/> false).</summary>
        internal static void Remove(IPhysicsWorld physics, bool hasHandle, StaticHandle handle)
        {
            if (physics is null) throw new ArgumentNullException(nameof(physics));
            if (hasHandle) physics.RemoveStatic(handle);
        }
    }
}
