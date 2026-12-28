using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal ulong CreateWaterOptics(ulong key, in WaterOpticsPayload payload)
    {
        RequireAssetOwner();
        var texels = payload.Scalars;
        fixed (float* pixels = texels)
        {
            var desc = new khaoz_assets_water_optics_desc
            {
                size = (uint)sizeof(khaoz_assets_water_optics_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                caller_key = key,
                pixels = pixels,
                pixel_bytes = checked((uint)texels.Length * sizeof(float)),
                width = (uint)payload.Width,
                height = (uint)payload.Height,
                mode = (uint)payload.Mode,
            };
            ulong field;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_water_optics_create(Token, &desc, &field, &refusal), refusal);
            return field;
        }
    }

    internal ulong CreateWaterBathymetry(ulong key, int resolution, ReadOnlySpan<byte> texels)
    {
        RequireAssetOwner();
        fixed (byte* pixels = texels)
        {
            var desc = new khaoz_assets_water_bathymetry_desc
            {
                size = (uint)sizeof(khaoz_assets_water_bathymetry_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                caller_key = key,
                pixels = pixels,
                pixel_bytes = (uint)texels.Length,
                resolution = (uint)resolution,
            };
            ulong field;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_water_bathymetry_create(Token, &desc, &field, &refusal), refusal);
            return field;
        }
    }

    internal ulong CreateWaterSpectrum(khaoz_assets_water_spectrum_desc desc, ReadOnlySpan<Vector4> waves)
    {
        RequireAssetOwner();
        fixed (Vector4* pixels = waves)
        {
            desc.size = (uint)sizeof(khaoz_assets_water_spectrum_desc);
            desc.version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION;
            desc.pixels = pixels;
            desc.pixel_bytes = checked((uint)waves.Length * (uint)sizeof(Vector4));
            ulong spectrum;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_water_spectrum_create(Token, &desc, &spectrum, &refusal), refusal);
            return spectrum;
        }
    }

    internal void UnpublishWaterField(ulong field)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_water_field_unpublish(Token, field, &refusal), refusal);
    }

    internal void ReadWaterField(ulong field, Span<byte> texels)
    {
        RequireAssetOwner();
        fixed (byte* pixels = texels)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_water_field_read(Token, field, pixels, (uint)texels.Length,
                &refusal), refusal);
        }
    }
}
