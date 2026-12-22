using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_render_decal_quality;

namespace KhaozEngine.Render3D.Internal;

internal readonly ref struct NativeGroundDecals
{
    internal readonly ReadOnlySpan<ShadowBlob> Blobs;
    internal readonly ReadOnlySpan<GroundDecal> Decals;
    internal readonly khaoz_render_decal_settings Settings;

    internal NativeGroundDecals(ReadOnlySpan<ShadowBlob> blobs, ReadOnlySpan<GroundDecal> decals,
        scoped in Matrix4x4 rasterViewProjection, GroundDecalQuality quality)
    {
        Blobs = blobs;
        Decals = decals;
        if (IsEmpty) return;
        Matrix4x4.Invert(rasterViewProjection, out var inverse);
        Settings = new()
        {
            quality = (uint)(quality == GroundDecalQuality.Full ? KHAOZ_RENDER_DECAL_FULL : KHAOZ_RENDER_DECAL_REDUCED),
            fused_transforms = NativeFrameMath.FusedTransforms,
        };
        WriteFloats(Settings.inverse_view_projection, inverse);
    }

    internal bool IsEmpty => Blobs.IsEmpty && Decals.IsEmpty;

    internal void WriteBlobs(Span<byte> payload)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_shadow_blob>(payload);
        for (int i = 0; i < Blobs.Length; i++)
        {
            ref readonly var blob = ref Blobs[i];
            ref var row = ref rows[i];
            row = new()
            {
                ground_y = blob.GroundY,
                radius = blob.Radius,
                strength = blob.Strength,
                height_above_ground = blob.HeightAboveGround,
            };
            WriteFloats(row.position, blob.Position);
        }
    }

    internal void WriteDecals(Span<byte> payload)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_ground_decal>(payload);
        for (int i = 0; i < Decals.Length; i++)
        {
            ref readonly var decal = ref Decals[i];
            ref var row = ref rows[i];
            row = new()
            {
                rotation = decal.Rotation,
                shape = (int)decal.Shape,
                blend = (int)decal.Blend,
                pattern = (int)decal.Pattern,
                void_fallback = decal.VoidFallback ? 1u : 0u,
                edge_thickness = decal.EdgeThickness,
                fill_fraction = decal.FillFraction,
                flash_add = decal.FlashAdd,
                y_tolerance = decal.YTolerance,
                max_step = decal.MaxStep,
                feather_width = decal.FeatherWidth,
                pattern_speed = decal.PatternSpeed,
                pattern_scale = decal.PatternScale,
                pattern_param = decal.PatternParam,
                interior_dim = decal.InteriorDim,
                rim_glow = decal.RimGlow,
                sweep_glow = decal.SweepGlow,
                sparkle = decal.Sparkle,
                runner = decal.Runner,
                base_fill = decal.BaseFill,
                edge_erosion = decal.EdgeErosion,
                void_dim = decal.VoidDim,
            };
            WriteFloats(row.center, decal.Center);
            WriteFloats(row.size, decal.Size);
            WriteFloats(row.fill_color, decal.FillColor.ToVector4());
            WriteFloats(row.outline_color, decal.OutlineColor.ToVector4());
            WriteFloats(row.accent_color, decal.AccentColor.ToVector4());
        }
    }

    private static void WriteFloats<T>(Span<float> destination, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(destination), in value);
}
