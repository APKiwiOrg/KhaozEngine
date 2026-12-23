using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Native.Interop.khaoz_render_post_flags;
using static KhaozEngine.Native.Interop.khaoz_render_quality_flags;

namespace KhaozEngine.Render3D.Internal;

internal readonly struct NativeFrameSettings
{
    internal readonly khaoz_render_post_settings Post;
    internal readonly khaoz_render_quality_settings Quality;
    internal readonly khaoz_render_shadow_settings Shadow;
    internal readonly khaoz_render_shadow_capture ShadowCapture;
    internal readonly khaoz_render_point_shadow_settings PointShadow;
    internal readonly khaoz_render_environment_settings Environment;
    internal readonly khaoz_render_ambient_occlusion AmbientOcclusion;
    private readonly Color[]? _palette;

    internal ReadOnlySpan<Color> Palette => _palette.AsSpan(0,
        Math.Min(_palette?.Length ?? 0, (int)KhaozNative.KHAOZ_RENDER_MAX_PALETTE_ENTRIES));

    internal NativeFrameSettings(PixelPostProcessSettings settings, AntiAliasing aa = default,
        bool mipDownsample = false, in khaoz_render_shadow_settings shadow = default,
        in khaoz_render_shadow_capture shadowCapture = default, ulong gradeLookKey = 0,
        in khaoz_render_point_shadow_settings pointShadow = default,
        in khaoz_render_environment_settings environment = default, khaoz_render_quality_flags temporal = 0,
        in khaoz_render_ambient_occlusion ambientOcclusion = default)
    {
        Post = CapturePost(settings, gradeLookKey);
        _palette = settings.Quantize ? settings.ActivePalette.Colors : null;
        Quality = new khaoz_render_quality_settings
        {
            render_scale = (uint)settings.EffectiveRenderScale,
            pixelated = settings.Pixelated ? 1u : 0u,
            sample_count = aa.Mode == AntiAliasingMode.Msaa ? (uint)aa.MsaaSamples : 1u,
            flags = (uint)temporal | (aa.UsesFxaa ? (uint)KHAOZ_RENDER_QUALITY_FXAA : 0u)
                | (mipDownsample ? (uint)KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE : 0u),
        };
        Shadow = shadow;
        ShadowCapture = shadowCapture;
        PointShadow = pointShadow;
        Environment = environment;
        AmbientOcclusion = ambientOcclusion;
    }

    internal static bool UsesColorGrade(PixelPostProcessSettings settings) =>
        settings.Hdr.Enabled && settings.ColorGrade.Look is { IsIdentity: false } && settings.ColorGrade.Strength != 0f;

    private static khaoz_render_post_settings CapturePost(PixelPostProcessSettings settings, ulong gradeLookKey)
    {
        khaoz_render_post_flags flags = 0;
        if (settings.Hdr.Enabled) flags |= KHAOZ_RENDER_POST_HDR;
        if (settings.Outline) flags |= KHAOZ_RENDER_POST_OUTLINE;
        if (settings.OutlineDistanceFade) flags |= KHAOZ_RENDER_POST_DISTANCE_FADE;
        if (settings.TransparentBackground) flags |= KHAOZ_RENDER_POST_TRANSPARENT;

        if (settings.Bloom.Enabled) flags |= KHAOZ_RENDER_POST_BLOOM;
        if (settings.Quantize)
        {
            flags |= KHAOZ_RENDER_POST_QUANTIZE;
            if (settings.Dither) flags |= KHAOZ_RENDER_POST_DITHER;
        }

        var packed = new khaoz_render_post_settings
        {
            flags = (uint)flags,
            exposure = settings.Hdr.Exposure,
            chroma_preservation = settings.Hdr.ChromaPreservation,
            tone_operator = (int)settings.Hdr.Operator,
            grade_strength = UsesColorGrade(settings) ? settings.ColorGrade.Strength : 0f,
            grade_look_key = gradeLookKey,
            outline_depth_threshold = settings.OutlineDepthThreshold,
            outline_normal_threshold = settings.OutlineNormalThreshold,
            outline_fade_start = settings.OutlineFadeStart,
            outline_fade_end = settings.OutlineFadeEnd,
            cel_bands = settings.CelBands,
            indirect_mode = (uint)settings.IndirectDiffuse,
            background = settings.Atmosphere.Enabled
                ? (uint)khaoz_render_background.KHAOZ_RENDER_BACKGROUND_ATMOSPHERE
                : (uint)settings.Background,
        };
        if (settings.Bloom.Enabled)
        {
            var bloom = settings.Bloom;
            int radius = Math.Clamp(bloom.Radius, 0, BloomMath.MaxRadius);
            packed.bloom_threshold = bloom.Threshold;
            packed.bloom_knee = bloom.Knee;
            packed.bloom_intensity = bloom.Intensity;
            packed.bloom_radius = (uint)radius;
            BloomTaps.Weights[radius].AsSpan(radius, radius + 1).CopyTo(packed.bloom_weights);
        }
        Copy(packed.key_direction, Vector3.Normalize(settings.LightDirection));
        Copy(packed.fill_direction, Vector3.Normalize(settings.FillLightDirection));
        Copy(packed.key_color, settings.LightColor.ToVector4());
        Copy(packed.fill_color, settings.FillLightColor.ToVector4());
        Copy(packed.ambient_color, settings.AmbientColor.ToVector4());
        Copy(packed.clear_color, settings.BackgroundColor.ToVector4());
        Copy(packed.outline_color, settings.OutlineColor.ToVector4());
        return packed;
    }

    private static class BloomTaps
    {
        internal static readonly float[][] Weights = Build();

        private static float[][] Build()
        {
            var weights = new float[BloomMath.MaxRadius + 1][];
            for (int radius = 0; radius < weights.Length; ++radius)
                weights[radius] = BloomMath.GaussianWeights(radius);
            return weights;
        }
    }

    private static void Copy<T>(Span<float> target, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
}

internal struct NativeFrameFeatures
{
    internal ulong Bits { get; private set; }

    internal void Add(NativeRendererFeature feature) => Bits |= 1UL << ((int)feature - 1);
    internal void AddWhen(bool required, NativeRendererFeature feature)
    {
        if (required) Add(feature);
    }

    internal void AddResourceGap(NativeResourceGap gap)
    {
        switch (gap)
        {
            case NativeResourceGap.None:
            case NativeResourceGap.ManagedRenderer:
            case NativeResourceGap.StaleMesh:
                break;
            case NativeResourceGap.Texture:
                Add(NativeRendererFeature.Texture);
                break;
            case NativeResourceGap.Prop:
                Add(NativeRendererFeature.Prop);
                break;
            case NativeResourceGap.Skinned:
                Add(NativeRendererFeature.Skinning);
                break;
            case NativeResourceGap.Splat:
                Add(NativeRendererFeature.Splat);
                Add(NativeRendererFeature.Terrain);
                break;
            case NativeResourceGap.TileGround:
                Add(NativeRendererFeature.TileGround);
                Add(NativeRendererFeature.Terrain);
                break;
            case NativeResourceGap.ProgressiveUpload:
                Add(NativeRendererFeature.ProgressiveUpload);
                break;
        }
    }
}
