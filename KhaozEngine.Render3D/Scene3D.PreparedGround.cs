using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D
{
    /// <summary>What a tile-ground upload works out from its mesh, done ahead of the scene thread.</summary>
    internal sealed class PreparedGroundUpload
    {
        internal PreparedGroundUpload(GltfMesh mesh, GroundUploadStreams streams)
        {
            Streams = streams;
            Indices16 = mesh.IndexFormat == Gpu.GpuIndexFormat.UInt32 ? null : MeshIndices.Narrow(streams.Indices);
            Publication = SceneUploadPublication.From(mesh);
            Slots = TileGroundPrograms.SlotsUsed(mesh.Vertices);
        }

        internal GroundUploadStreams Streams { get; }
        internal ushort[]? Indices16 { get; }
        internal SceneUploadPublication Publication { get; }
        internal ulong Slots { get; }
    }

    public sealed partial class Scene3D
    {
        /// <summary><see cref="LoadMesh(GltfMesh, TileGroundMaterialHandle)"/> with the work on the mesh already done.
        /// The streams have to be the ones of this mesh.</summary>
        internal MeshHandle LoadPreparedGround(GltfMesh mesh, PreparedGroundUpload prepared,
            TileGroundMaterialHandle material)
        {
            if (!material.IsValid) return LoadMesh(mesh);
            var needs = GroundLayerNeeds(material);
            TileGroundProgram program = needs is null
                ? TileGroundProgram.Plain : TileGroundPrograms.ForSlots(prepared.Slots, needs);
            return LoadMeshInternal(mesh, null, tileGroundMaterial: material.ListIndex, tileGroundProgram: program,
                prepared: prepared);
        }
    }
}
