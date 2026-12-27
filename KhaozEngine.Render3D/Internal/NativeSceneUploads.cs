using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Admitted uploads into the native renderer alone.</summary>
internal sealed class NativeSceneUploads(Scene3D scene, IGpuDevice device, NativeSceneAssets assets, GpuRetireQueue retired) : SceneUploadGpu
{
    internal override SceneUploadStage Open(SceneUploadData data) => new Stage(this, NativeMeshShape.Of(data));

    internal override (IGpuTexture? Texture, SceneUploadTarget Level0) CreateTexture(int slot, int width, int height, uint levels) =>
        (null, assets.BeginTexture(slot, width, height, levels));

    internal override void DropTexture(int slot, IGpuTexture? texture) => assets.RetireTexture(slot, retired);

    internal override void GenerateChain(MaterialTextureFill fill, string owner)
    {
        ulong transfer = assets.BeginTransfer();
        try { Submit(transfer, [fill], owner); }
        finally { assets.RetireTransfer(transfer, retired); }
    }

    // The native list is not in the register, so the one open recording of the device is looked up first.
    void Submit(ulong transfer, List<MaterialTextureFill> fills, string owner)
    {
        if (GpuRecording.OpenOwner(device) is { } open)
            throw new GpuNestedRecordingException(GpuNestedRecordingRefusal.RecordingAlreadyOpen,
                GpuNestedRecordingException.BuildMessage(open, owner))
            { Owner = open, Attempted = owner };
        List<MaterialTextureFill> owed = fills.FindAll(fill => !fill.ChainSubmitted);
        assets.SubmitTransfer(transfer, owed);
        foreach (MaterialTextureFill fill in owed) fill.MarkSubmitted();
    }

    sealed class Stage(NativeSceneUploads owner, NativeMeshShape shape) : SceneUploadStage
    {
        readonly NativeStagedMesh _mesh = owner.Assets.StageMesh(in shape);
        NativeStagedFoliage? _plants;
        ulong _transfer;
        int _streams, _bindings;

        internal override int Held => _streams;
        internal override int Capacity => _streams + _bindings;
        internal override void Reserve(int bindings) => _bindings = bindings;

        internal override SceneUploadTarget Create(SceneUploadStream stream, int bytes)
        {
            SceneUploadTarget target = stream switch
            {
                SceneUploadStream.FoliageAnchor => new RendererFilledTarget(),
                SceneUploadStream.Foliage => _plants!.Open(),
                _ => _mesh.Open(stream),
            };
            _streams++;
            return target;
        }

        internal override void CreateGroundAlbedo(int width, int height, int layers)
        {
            _mesh.OpenLayers(width, height, layers);
            _streams++;
        }

        internal override SceneUploadTarget GroundLevel(int width, uint level, uint layer) => _mesh.OpenLevel(level);
        internal override void OpenFoliage(ScenePreparedFoliage prepared) => _plants = owner.Assets.StageFoliage(prepared);
        internal override FoliageBatch PublishFoliage(ScenePreparedFoliage prepared) => owner.Scene.PublishStagedFoliage(prepared, _plants!);

        internal override bool HoldsCompletion => _transfer != 0;
        internal override void OpenCompletion() => _transfer = owner.Assets.BeginTransfer();
        internal override void Submit(List<MaterialTextureFill> fills, bool drain) =>
            owner.Submit(_transfer, fills, "Scene3D.ResourceUpload");
        internal override bool Completed => _transfer == 0 || owner.Assets.TransferReady(_transfer);

        internal override void CloseCompletion()
        {
            owner.Assets.ReleaseTransfer(_transfer);
            _transfer = 0;
        }

        internal override MeshHandle PublishMesh(in SceneUploadPublication mesh, in Scene3D.SurfaceMaps maps, long meshOrder) =>
            owner.Scene.PublishStagedMesh(in mesh, _mesh, in maps, meshOrder);

        // The native mesh took its domain with its other streams.
        internal override void PublishWaterDomain(MeshHandle mesh) { }

        internal override void RebindMaterialSets(Func<IGpuResourceSet, IGpuResourceSet> replacementFor) { }

        public override void Dispose()
        {
            try
            {
                _plants?.Dispose();
                _mesh.Dispose();
            }
            finally { CloseCompletion(); }
        }
    }

    NativeSceneAssets Assets => assets;
    Scene3D Scene => scene;
}
