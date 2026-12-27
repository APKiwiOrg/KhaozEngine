using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The optics fields of a native scene, under the handle, retirement and count rules of <see cref="WaterOpticsResources"/>.</summary>
internal sealed partial class NativeSceneAssets
{
    readonly Guid _opticsOwner = Guid.NewGuid();
    readonly MeshSlotMap _opticsSlots = new();
    readonly List<OpticsField> _opticsFields = [];

    readonly record struct OpticsField(ulong Token, WaterOpticsPayload Payload);

    internal WaterOpticsStats OpticsStats { get; private set; }

    internal static ulong OpticsKey(WaterOpticsHandle handle) =>
        ((ulong)(uint)handle.Generation << 32) | (uint)handle.Index;

    internal WaterOpticsHandle LoadOptics(in WaterOpticsPayload payload)
    {
        payload.ValidateForUpload();
        _opticsFields.EnsureCapacity(checked(_opticsSlots.SlotCount + 1));
        int index = _opticsSlots.Alloc(out int generation);
        var handle = new WaterOpticsHandle(_opticsOwner, index, generation);
        try
        {
            var field = new OpticsField(renderer.CreateWaterOptics(OpticsKey(handle), in payload), payload);
            if (index == _opticsFields.Count) _opticsFields.Add(field);
            else _opticsFields[index] = field;
        }
        catch
        {
            _opticsSlots.Free(index, generation);
            throw;
        }
        OpticsStats = OpticsStats with
        {
            LiveFields = OpticsStats.LiveFields + 1,
            LiveTextureBytes = OpticsStats.LiveTextureBytes + payload.TextureBytes,
            LiveRetainedCpuBytes = OpticsStats.LiveRetainedCpuBytes + payload.RetainedBytes,
            UploadCount = OpticsStats.UploadCount + 1,
        };
        return handle;
    }

    internal WaterOpticsPayload OpticsPayload(WaterOpticsHandle handle) => ResolveOptics(handle).Payload;

    OpticsField ResolveOptics(WaterOpticsHandle handle)
    {
        ObjectDisposedException.ThrowIf(renderer.IsClosed, this);
        if (!handle.IsValid || handle.Owner != _opticsOwner || !_opticsSlots.IsValid(handle.Index, handle.Generation))
            throw new ArgumentException("The optical field handle is foreign, stale or invalid.", nameof(handle));
        return _opticsFields[handle.Index];
    }

    // The unpublish refuses a wrong thread, so it runs before anything changes.
    internal void UnloadOptics(WaterOpticsHandle handle, GpuRetireQueue retire)
    {
        if (handle == default) return;
        var field = ResolveOptics(handle);
        renderer.UnpublishWaterField(field.Token);
        _opticsSlots.Free(handle.Index, handle.Generation);
        _opticsFields[handle.Index] = default;
        long texture = field.Payload.TextureBytes, retained = field.Payload.RetainedBytes;
        OpticsStats = OpticsStats with
        {
            LiveFields = OpticsStats.LiveFields - 1,
            LiveTextureBytes = OpticsStats.LiveTextureBytes - texture,
            LiveRetainedCpuBytes = OpticsStats.LiveRetainedCpuBytes - retained,
            RetiredTextureBytes = OpticsStats.RetiredTextureBytes + texture,
            RetiredRetainedCpuBytes = OpticsStats.RetiredRetainedCpuBytes + retained,
        };
        retire.Retire(new OpticsRetirement(this, new AssetRetirement(renderer, field.Token), texture, retained));
    }

    internal void ReadOptics(WaterOpticsHandle handle, Span<byte> destination) =>
        renderer.ReadWaterField(ResolveOptics(handle).Token, destination);

    // The renderer has freed every live field by now, and the queue still counts the retired ones down.
    void ClearOptics()
    {
        _opticsFields.Clear();
        OpticsStats = OpticsStats with { LiveFields = 0, LiveTextureBytes = 0, LiveRetainedCpuBytes = 0 };
    }

    sealed class OpticsRetirement(NativeSceneAssets owner, AssetRetirement field, long texture, long retained)
        : IDisposable
    {
        public void Dispose()
        {
            field.Dispose();
            owner.OpticsStats = owner.OpticsStats with
            {
                RetiredTextureBytes = owner.OpticsStats.RetiredTextureBytes - texture,
                RetiredRetainedCpuBytes = owner.OpticsStats.RetiredRetainedCpuBytes - retained,
            };
        }
    }
}
