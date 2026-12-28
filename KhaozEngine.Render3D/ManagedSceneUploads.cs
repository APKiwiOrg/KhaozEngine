using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

/// <summary>Admitted uploads into the scene's managed buffers, textures and sets.</summary>
internal sealed class ManagedSceneUploads(Scene3D scene, IGpuDevice device,
    Func<Scene3D.TextureHandle, IGpuTexture?> materialTexture) : SceneUploadGpu
{
    internal override SceneUploadStage Open(SceneUploadData data) => new Stage(scene, device, materialTexture);

    // The description LoadTexture builds for the full chain, so a shared texture is the same whichever path made it.
    internal override (IGpuTexture? Texture, SceneUploadTarget Level0) CreateTexture(int slot, int width, int height, uint levels)
    {
        IGpuTexture texture = device.Factory.CreateTexture(new GpuTextureDescription((uint)width, (uint)height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled | (levels > 1 ? GpuTextureUsage.GenerateMipmaps : 0), levels));
        return (texture, new TextureTarget(device, texture, width, 0, 0));
    }

    internal override void DropTexture(int slot, IGpuTexture? texture) => texture?.Dispose();

    internal override void GenerateChain(MaterialTextureFill fill, string owner) =>
        TextureUploads.GenerateChain(device, materialTexture(fill.Texture)!, owner, fill.MarkSubmitted);

    sealed class BufferTarget(IGpuDevice device, IGpuBuffer buffer) : SceneUploadTarget
    {
        internal override void Write(byte[] bytes, int offset, int count) =>
            device.UpdateBuffer(buffer, (uint)offset, (ReadOnlySpan<byte>)bytes.AsSpan(offset, count));
    }

    sealed class TextureTarget(IGpuDevice device, IGpuTexture texture, int width, uint level, uint layer) : SceneUploadTarget
    {
        internal override void Write(byte[] bytes, int offset, int count)
        {
            int rowBytes = checked(width * 4);
            byte[] row = bytes.AsSpan(offset, count).ToArray();
            device.UpdateTexture(texture, row, (uint)(offset % rowBytes / 4), (uint)(offset / rowBytes), (uint)(count / 4), 1, level, layer);
        }
    }

    sealed class Stage(Scene3D scene, IGpuDevice device,
        Func<Scene3D.TextureHandle, IGpuTexture?> materialTexture) : SceneUploadStage
    {
        readonly List<IDisposable> _owned = new();
        readonly IGpuBuffer?[] _buffers = new IGpuBuffer?[(int)SceneUploadStream.Foliage + 1];
        IGpuTexture? _groundAlbedo;
        IGpuFence? _completion;
        IGpuCommandList? _barrier;

        internal override int Held => _owned.Count;
        internal override int Capacity => _owned.Capacity;
        internal override void Reserve(int bindings) => _owned.Capacity = checked(_owned.Count + bindings);

        T Own<T>(T resource) where T : IDisposable { _owned.Add(resource); return resource; }

        internal override SceneUploadTarget Create(SceneUploadStream stream, int bytes)
        {
            GpuBufferUsage usage = stream switch
            {
                SceneUploadStream.Indices => GpuBufferUsage.IndexBuffer,
                SceneUploadStream.WaterDomain => GpuBufferUsage.StructuredBufferReadOnly,
                SceneUploadStream.Glow or SceneUploadStream.GroundParams or SceneUploadStream.FoliageAnchor => GpuBufferUsage.UniformBuffer,
                _ => GpuBufferUsage.VertexBuffer,
            };
            IGpuBuffer buffer = Own(device.Factory.CreateBuffer(new(checked((uint)Scene3D.Align(bytes, 4)), usage,
                stream == SceneUploadStream.WaterDomain ? 16u : 0u)));
            _buffers[(int)stream] = buffer;
            return new BufferTarget(device, buffer);
        }

        internal override void CreateGroundAlbedo(int width, int height, int layers) =>
            _groundAlbedo = Own(device.Factory.CreateTexture(GpuTextureDescription.Texture2DArray(
                (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled,
                (uint)layers, TileGroundMaterialConfig.MipLevelCount(width, height))));

        internal override SceneUploadTarget GroundLevel(int width, uint level, uint layer) =>
            new TextureTarget(device, _groundAlbedo!, width, level, layer);

        internal override bool HoldsCompletion => _barrier is not null || _completion is not null;

        internal override void OpenCompletion()
        {
            if (!device.Capabilities.SupportsCompletionFences) return;
            _completion = Own(device.Factory.CreateFence());
            _barrier = Own(device.Factory.CreateCommandList());
        }

        internal override void Submit(List<MaterialTextureFill> fills, bool drain)
        {
            const string owner = "Scene3D.ResourceUpload";
            if (_completion is not null)
            {
                List<MaterialTextureFill>? recorded;
                using (GpuRecording.Open(device, _barrier!, owner)) recorded = RecordChains(_barrier!, fills);
                device.Submit(_barrier!, _completion);
                MarkSubmitted(recorded);
                return;
            }
            // Without a completion fence a chain still needs a list of its own, and the drain proves it.
            IGpuCommandList? chains = null;
            try
            {
                if (!fills.TrueForAll(fill => fill.ChainSubmitted))
                {
                    chains = device.Factory.CreateCommandList();
                    List<MaterialTextureFill>? recorded;
                    using (GpuRecording.Open(device, chains, owner)) recorded = RecordChains(chains, fills);
                    device.Submit(chains);
                    MarkSubmitted(recorded);
                }
                if (drain || chains is not null) device.WaitForIdle();
            }
            finally { chains?.Dispose(); }
        }

        List<MaterialTextureFill>? RecordChains(IGpuCommandList list, List<MaterialTextureFill> fills)
        {
            List<MaterialTextureFill>? recorded = null;
            foreach (MaterialTextureFill fill in fills)
            {
                if (fill.ChainSubmitted) continue;
                list.GenerateMipmaps(materialTexture(fill.Texture)!);
                (recorded ??= new()).Add(fill);
            }
            return recorded;
        }

        static void MarkSubmitted(List<MaterialTextureFill>? recorded)
        {
            if (recorded is null) return;
            foreach (MaterialTextureFill fill in recorded) fill.MarkSubmitted();
        }

        internal override bool Completed => _completion is not { Signaled: false };

        // Some backends retain command arrays here.
        internal override void CloseCompletion()
        {
            if (_barrier is not null) { _barrier.Dispose(); _owned.Remove(_barrier); _barrier = null; }
            if (_completion is not null) { _completion.Dispose(); _owned.Remove(_completion); _completion = null; }
        }

        IGpuBuffer? BufferOf(SceneUploadStream stream) => _buffers[(int)stream];

        internal override MeshHandle PublishMesh(in SceneUploadPublication mesh, in Scene3D.SurfaceMaps maps, long meshOrder) =>
            scene.PublishUploadedMesh(mesh, BufferOf(SceneUploadStream.Vertices)!, BufferOf(SceneUploadStream.OutlineNormals)!,
                BufferOf(SceneUploadStream.Indices)!, materialTexture(maps.Albedo), materialTexture(maps.Normal),
                materialTexture(maps.Roughness), materialTexture(maps.Emissive), BufferOf(SceneUploadStream.Glow),
                _groundAlbedo, BufferOf(SceneUploadStream.GroundParams), _owned, meshOrder);

        internal override void PublishWaterDomain(MeshHandle mesh)
        {
            if (BufferOf(SceneUploadStream.WaterDomain) is { } domain) scene.PublishWaterDomain(mesh, domain);
        }

        internal override FoliageBatch PublishFoliage(ScenePreparedFoliage prepared) =>
            scene.PublishPreparedFoliage(prepared, BufferOf(SceneUploadStream.Foliage), BufferOf(SceneUploadStream.FoliageAnchor)!, _owned);

        internal override void RebindMaterialSets(Func<IGpuResourceSet, IGpuResourceSet> replacementFor)
        {
            for (int i = 0; i < _owned.Count; i++)
                if (_owned[i] is IGpuResourceSet set) _owned[i] = replacementFor(set);
        }

        public override void Dispose()
        {
            try { for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose(); }
            finally { _owned.Clear(); _owned.Capacity = 0; }
        }
    }
}
