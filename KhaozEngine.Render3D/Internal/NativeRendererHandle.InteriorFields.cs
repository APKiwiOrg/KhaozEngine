using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal ulong CreateInteriorField(ulong key, int cells, ReadOnlySpan<byte> texels)
    {
        RequireAssetOwner();
        fixed (byte* pixels = texels)
        {
            var desc = new khaoz_assets_interior_field_desc
            {
                size = (uint)sizeof(khaoz_assets_interior_field_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                caller_key = key,
                pixels = pixels,
                pixel_bytes = (uint)texels.Length,
                cells = (uint)cells,
            };
            ulong field;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_interior_field_create(Token, &desc, &field, &refusal), refusal);
            return field;
        }
    }

    internal void UnpublishInteriorField(ulong field)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_interior_field_unpublish(Token, field, &refusal), refusal);
    }

    internal void ReadInteriorField(ulong field, Span<byte> texels)
    {
        RequireAssetOwner();
        fixed (byte* pixels = texels)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_interior_field_read(Token, field, pixels, (uint)texels.Length,
                &refusal), refusal);
        }
    }
}
