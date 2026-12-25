using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_assets_foliage_patch_flags;

namespace KhaozEngine.Render3D.Internal;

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
            ReportFoliageFailure(error);
        }
    }

    internal void RetireFoliage(FoliageBatch batch, GpuRetireQueue retire)
    {
        if (batch.NativeToken == 0) return;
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

    static void ReportFoliageFailure(Exception failure)
    {
        try
        {
            Log.For<NativeSceneAssets>().Error($"Could not upload a foliage batch. {failure.Message}");
        }
        catch
        {
            // A caller-supplied clock can throw while reporting.
        }
    }
}
