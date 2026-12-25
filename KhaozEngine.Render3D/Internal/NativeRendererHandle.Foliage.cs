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
            var desc = new khaoz_assets_foliage_batch_desc
            {
                size = (uint)sizeof(khaoz_assets_foliage_batch_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                caller_key = key,
                instances = instanceBytes,
                patches = patchBytes,
                instance_count = (uint)instances.Length,
                instance_bytes = checked((uint)instances.Length * (uint)sizeof(ModelRenderer.FoliageInstanceData)),
                patch_count = (uint)patches.Length,
                patch_bytes = checked((uint)patches.Length * (uint)sizeof(khaoz_assets_foliage_patch)),
            };
            ulong batch;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_foliage_batch_create(Token, &desc, &batch, &refusal), refusal);
            return batch;
        }
    }

    internal void UnpublishFoliageBatch(ulong batch)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckAssetCall(KhaozNative.khaoz_assets_foliage_batch_unpublish(Token, batch, &refusal), refusal);
    }
}
