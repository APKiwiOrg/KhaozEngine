using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

/// <summary>One admitted upload. Publication transfers ownership to the scene. Cancellation retires behind its
/// completion barrier and releases its remaining lease only after destruction.
/// <para>
/// Its material maps are the scene's resident textures (issue #1776): one per image identity, shared with every other
/// upload and convenience load that names the image, and held by reference from preparation until the upload is
/// cancelled or its resource is released. The first upload to name an image creates the texture and its claim pays
/// for it. Every upload naming the image writes its level-0 rows after its own buffers, so an image a batch shares is
/// written once, and the first to finish generates its chain in the recording its completion fence proves. That chain
/// counts once the recording is submitted, so an upload whose recording or submission fails leaves it to the texture's
/// next owner. A glow owns a parameter block written with the upload's buffers.
/// </para></summary>
public sealed class SceneResourceUpload : IDisposable
{
    readonly Scene3D _scene;
    readonly SceneUploadStage _stage;
    readonly ISceneUploadReservation _reservation;
    readonly SceneUploadLease _lease;
    readonly long _meshOrder;
    SceneUploadData? _data;
    SceneUploadPublication? _publication;
    readonly List<SceneUploadTransfer> _transfers = new();
    // The resident textures this upload holds a reference to, and the fills of those still owed writes. The ones it
    // created survive under its reservation until destroyed, so they count in its retained inventory.
    readonly List<Scene3D.TextureHandle> _resident = new();
    readonly List<MaterialTextureFill> _fills = new();
    int _created;
    Scene3D.SurfaceMaps _maps;
    int _nextTransfer;
    bool _submitted, _published, _disposed, _retiring, _transferSettled;
    internal bool HoldsInputsForTests => _data is not null;
    internal int TransferCapacityForTests => _transfers.Capacity;
    internal bool HoldsCompletionResourcesForTests => !_retiring && _stage.HoldsCompletion;
    internal int OwnedCapacityForTests => _stage.Capacity;
    internal MeshHandle PublishedMesh { get; private set; }
    internal FoliageBatch? PublishedFoliage { get; private set; }
    public SceneUploadDemand Demand { get; }
    public ScenePreparedFoliage? PreparedFoliage { get; private set; }

    internal SceneResourceUpload(Scene3D scene, SceneUploadGpu gpu, SceneUploadData data,
        SceneUploadDemand demand, ISceneUploadReservation reservation)
    {
        _scene = scene; _stage = gpu.Open(data); _data = data; Demand = demand; _reservation = reservation;
        _lease = new SceneUploadLease(reservation);
        _meshOrder = data.BorrowMesh is null ? 0 : scene.ReserveMeshOrder();
        if (data.BorrowMesh is { } mesh)
            _publication = SceneUploadPublication.From(mesh) with
            {
                AlphaCutoff = data.BorrowMaps?.AlphaCutoff ?? 0,
                Ground = data.GroundMaterial is not null,
                Sampler = data.GroundMaterial?.Sampler,
                OpaqueFoliage = FoliageMaterial.IsOpaque(data.BorrowMaps is { } maps && HasMaterial(maps),
                    data.BorrowMaps?.AlphaCutoff ?? 0, mesh.Vertices)
            };
    }

    // Whether the maps bind a model material set: any map, or a glow, which binds its own parameter block.
    static bool HasMaterial(in GltfMaterialMaps maps) =>
        maps.Albedo is not null || maps.Normal is not null || maps.Roughness is not null || maps.Emissive is not null ||
        maps.EmissiveFactor != Vector3.Zero;

    bool BindsMaterial => _maps.Albedo.IsValid || _maps.Normal.IsValid || _maps.Roughness.IsValid || _maps.Emissive.IsValid ||
        _maps.EmissiveFactor != Vector3.Zero;

    internal void Prepare()
    {
        var data = _data!;
        if (data.BorrowMesh is { } mesh)
        {
            Stream(SceneUploadStream.Vertices, MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()).ToArray());
            Stream(SceneUploadStream.OutlineNormals, MemoryMarshal.AsBytes(OutlineNormalBuilder.Build(mesh.Vertices, mesh.Indices32).AsSpan()).ToArray());
            Stream(SceneUploadStream.Indices, mesh.IndexFormat == GpuIndexFormat.UInt32
                ? MemoryMarshal.AsBytes(mesh.Indices32.AsSpan()).ToArray()
                : MemoryMarshal.AsBytes(MeshIndices.Narrow(mesh.Indices32).AsSpan()).ToArray());
            if (data.BorrowMaps is { } maps)
            {
                _maps = new(Resident(maps.Albedo), Resident(maps.Normal), Resident(maps.Roughness), maps.AlphaCutoff,
                    Resident(maps.Emissive), maps.EmissiveFactor);
                if (maps.EmissiveFactor != Vector3.Zero) Stream(SceneUploadStream.Glow, MaterialParams(maps.EmissiveFactor));
            }
            if (!data.BorrowClipData.IsEmpty) Stream(SceneUploadStream.WaterDomain, data.BorrowClipData.ToArray());
            if (data.GroundMaterial is { } ground)
            {
                _stage.CreateGroundAlbedo(ground.Width, ground.Height, ground.BorrowLayers.Count);
                for (int i = 0; i < ground.BorrowLayers.Count; i++)
                    Mips(ground.BorrowLayers[i].AlbedoRgba, ground.Width, ground.Height, (uint)i);
                Stream(SceneUploadStream.GroundParams, MemoryMarshal.AsBytes(TileGroundMaterialConfig.BuildParams(
                    ground.BorrowLayers, ground.BaseSpecularStrength).AsSpan()).ToArray());
            }
        }
        if (data.Foliage is { } source)
        {
            PreparedFoliage = _scene.PrepareFoliageUpload(source, Demand);
            _stage.OpenFoliage(PreparedFoliage);
            Stream(SceneUploadStream.FoliageAnchor, new byte[256]);
            if (!PreparedFoliage.BorrowPackedInstances.IsEmpty)
                Stream(SceneUploadStream.Foliage, PreparedFoliage.BorrowPackedInstances.ToArray());
        }
        _stage.OpenCompletion();
        if (_transfers.Count == 0 && _fills.TrueForAll(fill => fill.Written)) CompleteTransfer();
        // Packing has copied every plant row, and a borrowed row must not outlive this call.
        if (data.Foliage is not null) _data = null;
    }

    void Stream(SceneUploadStream stream, byte[] bytes) =>
        _transfers.Add(new SceneUploadTransfer(_stage.Create(stream, bytes.Length), bytes));

    // A reference to the scene's texture for a map, created by this upload when the scene does not hold its identity.
    Scene3D.TextureHandle Resident(DecodedImage? image)
    {
        if (image is not { } i) return default;
        (Scene3D.TextureHandle handle, MaterialTextureFill? fill, bool created) = _scene.AcquireAdmittedTexture(i, _lease);
        _resident.Add(handle);
        if (created) _created++;
        if (fill is not null && !_fills.Contains(fill)) _fills.Add(fill);
        return handle;
    }

    static byte[] MaterialParams(Vector3 emissive)
    {
        var block = new ModelRenderer.MaterialParamsUbo { Emissive = new Vector4(emissive, 0f) };
        return MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref block, 1)).ToArray();
    }

    // A ground array is never shared, so it writes every level of its chain by bounded rows.
    void Mips(byte[] pixels, int width, int height, uint layer)
    {
        uint mip = 0;
        while (true)
        {
            _transfers.Add(new SceneUploadTransfer(_stage.GroundLevel(width, mip++, layer), pixels, checked(width * 4)));
            if (width == 1 && height == 1) break;
            int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
            pixels = SceneUploadMips.Downsample(pixels, width, height, w, h);
            (width, height) = (w, h);
        }
    }

    /// <summary>True only when every copy completed, including the final GPU completion fence.</summary>
    public bool Ready
    {
        get
        {
            if (_disposed || !_submitted || !_stage.Completed) return false;
            if (!_transferSettled)
            {
                // Completion machinery is transfer workspace too.
                _stage.CloseCompletion();
                ReleaseInputs();
                int bindings = (_publication?.BindingCount(_maps.Albedo.IsValid, BindsMaterial) ?? 0) +
                    (PreparedFoliage is not null ? 1 : 0);
                _stage.Reserve(bindings);
                _reservation.TransferCompleted();
                _reservation.InputsReleased(SceneResourceCpuInventory.Measure(checked(_stage.Held + bindings), _publication.HasValue,
                    PreparedFoliage, _created));
                _transferSettled = true;
            }
            return true;
        }
    }

    /// <summary>Copy at most allowance bytes. Writes progress within bounded rows: this upload's buffers and ground
    /// array first, then the level-0 rows its shared material textures still owe. An allowance too small for one
    /// RGBA texel makes no progress. Admission is independent of this budget.</summary>
    public long Advance(long allowance)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (allowance < 0) throw new ArgumentOutOfRangeException(nameof(allowance));
        if (_published || _submitted) return 0;
        _scene.RequireUploadOwnerThread();
        long copied = 0;
        try
        {
            while (_nextTransfer < _transfers.Count && copied < allowance)
            {
                var transfer = _transfers[_nextTransfer];
                long written = transfer.Advance(allowance - copied);
                copied += written;
                if (transfer.Finished) _nextTransfer++;
                else if (written == 0) break;
            }
            // A fill another upload began, or was cancelled out of, finishes here as readily as one this upload began.
            if (_nextTransfer == _transfers.Count)
                foreach (MaterialTextureFill fill in _fills)
                {
                    while (!fill.Written && copied < allowance)
                    {
                        long written = fill.Advance(allowance - copied);
                        if (written == 0) break;
                        copied += written;
                    }
                    if (!fill.Written) break;
                }
            if (_nextTransfer == _transfers.Count && _fills.TrueForAll(fill => fill.Written)) CompleteTransfer();
            return copied;
        }
        catch { Dispose(); throw; }
    }

    // A chain counts once the submission carrying it is accepted. Recording, End or submission throwing leaves every
    // fill this recorded still owed, and Advance cancels this upload, so a surviving owner generates the chain.
    void CompleteTransfer()
    {
        if (_submitted) return;
        _stage.Submit(_fills, Demand.TransferBytes > 0);
        _submitted = true;
    }

    /// <summary>Publish once, after readiness. Draw submissions can only resolve this accepted handle.</summary>
    public SceneResourceHandle Publish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_published || !Ready) throw new InvalidOperationException("Resource must be ready and unpublished.");
        SceneResourceHandle handle = default;
        try
        {
            if (_publication is { } mesh)
                PublishedMesh = _stage.PublishMesh(in mesh, in _maps, _meshOrder);
            _stage.PublishWaterDomain(PublishedMesh);
            if (PreparedFoliage is { } prepared) PublishedFoliage = _stage.PublishFoliage(prepared);
            handle = _scene.PublishResource(this);
            _reservation.Published(handle);
            _published = true;
            return handle;
        }
        catch
        {
            if (handle.Value != 0) _scene.ForgetFailedPublication(handle);
            Dispose(); throw;
        }
    }
    /// <summary>Cancel before publication. A published upload is owned by ReleaseResource instead.</summary>
    public void Dispose()
    {
        if (_disposed || _published) return;
        Retire();
    }
    internal void Retire()
    {
        if (_retiring) return;
        _scene.RequireUploadOwnerThread();
        _retiring = true; _disposed = true;
        _reservation.Retiring();
        // Mesh and foliage entries borrow this upload's buffers. Remove their visibility before retiring the
        // complete ownership group, whose final callback releases admission after every object is destroyed.
        _scene.DetachUploadedResource(PublishedMesh, PublishedFoliage);
        _publication = null;
        PublishedFoliage = null; PreparedFoliage = null;
        _scene.RetireUpload(this, new Retirement(_stage, _lease));
        // The sets naming the resident textures are queued above. A texture whose last reference this was retires
        // behind them, and one this upload created settles its lease only once destroyed.
        foreach (Scene3D.TextureHandle texture in _resident) _scene.ReleaseMaterialTexture(texture);
        _resident.Clear(); _fills.Clear();
        ReleaseInputs();
        _maps = default;
    }
    void ReleaseInputs() { _transfers.Clear(); _transfers.Capacity = 0; _data = null; }
    internal void RebindMaterialSets(Func<IGpuResourceSet, IGpuResourceSet> replacementFor) => _stage.RebindMaterialSets(replacementFor);
    sealed class Retirement(SceneUploadStage stage, SceneUploadLease lease) : IDisposable
    {
        bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { stage.Dispose(); }
            finally { lease.Settle(); }
        }
    }
}
