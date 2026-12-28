using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal ulong CreateFoliageBatch(ulong key, ReadOnlySpan<ModelRenderer.FoliageInstanceData> instances,
        ReadOnlySpan<khaoz_assets_foliage_patch> patches)
    {
        RequireAssetOwner();
        fixed (ModelRenderer.FoliageInstanceData* instanceBytes = instances)
        fixed (khaoz_assets_foliage_patch* patchBytes = patches)
        {
            var desc = DescribeFoliage(instances.Length, patchBytes, patches.Length);
            desc.caller_key = key;
            desc.instances = instanceBytes;
            ulong batch;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_foliage_batch_create(Token, &desc, &batch, &refusal), refusal);
            return batch;
        }
    }

    /// <summary>Begins a batch that stands at an anchor, with every patch but none of its plants.</summary>
    internal ulong BeginFoliageBatch(int instances, ReadOnlySpan<khaoz_assets_foliage_patch> patches, RenderAnchor anchor)
    {
        fixed (khaoz_assets_foliage_patch* patchBytes = patches)
        {
            var desc = DescribeFoliage(instances, patchBytes, patches.Length);
            desc.flags = (uint)khaoz_assets_foliage_flags.KHAOZ_ASSETS_FOLIAGE_ANCHORED;
            (desc.anchor[0], desc.anchor[1], desc.anchor[2]) = (anchor.X, anchor.Y, anchor.Z);
            return BeginStaged(khaoz_assets_kind.KHAOZ_ASSETS_FOLIAGE_BATCH, new() { foliage_batch = &desc });
        }
    }

    static khaoz_assets_foliage_batch_desc DescribeFoliage(int instances, khaoz_assets_foliage_patch* patches, int patchCount) => new()
    {
        size = (uint)sizeof(khaoz_assets_foliage_batch_desc),
        version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
        patches = patches,
        instance_count = (uint)instances,
        instance_bytes = checked((uint)instances * (uint)sizeof(ModelRenderer.FoliageInstanceData)),
        patch_count = (uint)patchCount,
        patch_bytes = checked((uint)patchCount * (uint)sizeof(khaoz_assets_foliage_patch)),
    };

    internal void PublishFoliageBatch(ulong batch, ulong key) => PublishStaged(batch, key, []);

    internal void UnpublishFoliageBatch(ulong batch)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_foliage_batch_unpublish(Token, batch, &refusal), refusal);
    }
}
