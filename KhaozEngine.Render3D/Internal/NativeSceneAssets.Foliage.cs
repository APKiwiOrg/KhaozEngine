using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_assets_foliage_patch_flags;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The native batch of an admitted upload until the scene publishes it, or zero for foliage without a plant.</summary>
internal sealed class NativeStagedFoliage(NativeRendererHandle renderer, ulong batch) : IDisposable
{
    internal ulong Batch { get; private set; } = batch;

    internal SceneUploadTarget Open() => new NativeStreamTarget(renderer, Batch, khaoz_assets_stream.KHAOZ_ASSETS_STREAM_INSTANCES);

    /// <summary>The scene owns the batch from here on.</summary>
    internal ulong Take()
    {
        ulong taken = Batch;
        Batch = 0;
        return taken;
    }

    public void Dispose() => renderer.ReleaseAsset(Take());
}

/// <summary>Counts the bytes of a block that the native renderer fills itself.</summary>
internal sealed class RendererFilledTarget : SceneUploadTarget
{
    internal override void Write(byte[] bytes, int offset, int count) { }
}

internal sealed partial class NativeSceneAssets
{
    /// <summary>Hands a batch its native instances once. A batch the GPU has no room for keeps its packed copy, and the next view tries again.</summary>
    internal void LoadFoliage(FoliageBatch batch)
    {
        if (batch.PacketKey == 0 || batch.Pending is not { } instances) return;
        try
        {
            batch.NativeToken = renderer.CreateFoliageBatch(batch.PacketKey, instances, PackPatches(batch.Layout.Patches));
            batch.Pending = null;
        }
        catch (NativeRendererException error) when (error.Reason
            is NativeRendererRefusal.AssetGpuFailure or NativeRendererRefusal.AssetHostAllocation)
        {
            _unreported.Add($"Could not upload a foliage batch. {error.Message}");
        }
    }

    internal NativeStagedFoliage StageFoliage(ScenePreparedFoliage prepared)
    {
        var layout = prepared.Layout!;
        return new(renderer, layout.Instances.Length == 0 ? 0
            : renderer.BeginFoliageBatch(layout.Instances.Length, PackPatches(layout.Patches), prepared.Anchor));
    }

    /// <summary>Takes over the written plants of an admitted upload. A batch without a plant never reaches a packet.</summary>
    internal void PublishFoliage(FoliageBatch batch, NativeStagedFoliage staged)
    {
        if (staged.Batch == 0) return;
        renderer.PublishFoliageBatch(staged.Batch, batch.PacketKey);
        batch.NativeToken = staged.Take();
    }

    internal void RetireFoliage(FoliageBatch batch, GpuRetireQueue retire)
    {
        // The batches of a closed renderer left with it.
        if (batch.NativeToken == 0 || renderer.IsClosed) return;
        renderer.UnpublishFoliageBatch(batch.NativeToken);
        retire.Retire(new AssetRetirement(renderer, batch.NativeToken));
        batch.NativeToken = 0;
    }

    static khaoz_assets_foliage_patch[] PackPatches(FoliagePatch[] patches)
    {
        var packed = new khaoz_assets_foliage_patch[patches.Length];
        for (int i = 0; i < packed.Length; i++)
        {
            ref readonly var patch = ref patches[i];
            packed[i] = new()
            {
                mesh_key = MeshKey(patch.Mesh),
                first_instance = (uint)patch.Start,
                instance_count = (uint)patch.Count,
                max_height = patch.MaxHeight,
                lean_height = patch.MaxLeanHeight,
                shiver_height = patch.ShiverHeight,
                wind_scale_height = patch.WindScaleHeight,
                flags = (patch.CastsShadows ? (uint)KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS : 0u)
                    | (patch.HasCustomMotion ? (uint)KHAOZ_ASSETS_FOLIAGE_CUSTOM_MOTION : 0u),
            };
            Put(packed[i].bounds_min, patch.Bounds.Min);
            Put(packed[i].bounds_max, patch.Bounds.Max);
            Put(packed[i].root_min, patch.RootMin);
            Put(packed[i].root_max, patch.RootMax);
        }
        return packed;

        static void Put<T>(Span<float> target, in T value) where T : unmanaged =>
            MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
    }
}
