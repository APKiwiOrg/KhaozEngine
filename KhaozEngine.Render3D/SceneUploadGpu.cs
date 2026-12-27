using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

/// <summary>Where one run of an admitted upload's bytes goes.</summary>
internal abstract class SceneUploadTarget
{
    /// <summary>Writes the bytes that follow the last ones written.</summary>
    internal abstract void Write(byte[] bytes, int offset, int count);
}

/// <summary>The buffers an admitted upload fills.</summary>
internal enum SceneUploadStream { Vertices, OutlineNormals, Indices, Glow, WaterDomain, GroundParams, FoliageAnchor, Foliage }

/// <summary>What the admitted uploads of a scene are made of, chosen once with its renderer.</summary>
internal abstract class SceneUploadGpu
{
    /// <summary>The GPU side of one upload. Opening it creates nothing.</summary>
    internal abstract SceneUploadStage Open(SceneUploadData data);

    /// <summary>Makes the texture of a slot. The managed object is null when the native renderer holds it alone.</summary>
    internal abstract (IGpuTexture? Texture, SceneUploadTarget Level0) CreateTexture(int slot, int width, int height, uint levels);

    /// <summary>Takes back a texture that nothing has written or named.</summary>
    internal abstract void DropTexture(int slot, IGpuTexture? texture);

    /// <summary>Generates the smaller levels of a written texture outside any upload.</summary>
    internal abstract void GenerateChain(MaterialTextureFill fill, string owner);
}

/// <summary>What one admitted upload holds on the GPU, from its first buffer to its retirement.</summary>
internal abstract class SceneUploadStage : IDisposable
{
    internal abstract SceneUploadTarget Create(SceneUploadStream stream, int bytes);
    internal abstract void CreateGroundAlbedo(int width, int height, int layers);

    /// <summary>Names the plants before their streams are created.</summary>
    internal virtual void OpenFoliage(ScenePreparedFoliage prepared) { }
    internal abstract SceneUploadTarget GroundLevel(int width, uint level, uint layer);

    /// <summary>The GPU objects this upload holds, without its shared textures and its completion.</summary>
    internal abstract int Held { get; }
    internal abstract int Capacity { get; }

    /// <summary>Makes room for the sets that publication adds.</summary>
    internal abstract void Reserve(int bindings);

    internal abstract bool HoldsCompletion { get; }
    internal abstract void OpenCompletion();

    /// <summary>Submits the chains these textures still owe, with the completion of every write before it.</summary>
    internal abstract void Submit(List<MaterialTextureFill> fills, bool drain);
    internal abstract bool Completed { get; }
    internal abstract void CloseCompletion();

    internal abstract MeshHandle PublishMesh(in SceneUploadPublication mesh, in Scene3D.SurfaceMaps maps, long meshOrder);
    internal abstract void PublishWaterDomain(MeshHandle mesh);
    internal abstract FoliageBatch PublishFoliage(ScenePreparedFoliage prepared);
    internal abstract void RebindMaterialSets(Func<IGpuResourceSet, IGpuResourceSet> replacementFor);
    public abstract void Dispose();
}
