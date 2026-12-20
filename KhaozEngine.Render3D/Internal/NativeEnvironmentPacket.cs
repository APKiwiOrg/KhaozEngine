using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_environment_flags;

namespace KhaozEngine.Render3D.Internal;

internal static class NativeEnvironmentPacket
{
    internal static khaoz_render_environment_settings Capture(PixelPostProcessSettings post, float absoluteEyeY)
    {
        khaoz_render_atmosphere_sample sample = default;
        if (!post.Atmosphere.Enabled && post.IndirectDiffuse == IndirectDiffuseMode.Directional)
            WriteIrradiance(ref sample, post.AmbientIrradiance);
        if (post.Background != BackgroundMode.Sky) return new() { sample = sample };

        var sky = post.Sky;
        var environment = new khaoz_render_environment_settings
        {
            flags = (uint)KHAOZ_RENDER_ENVIRONMENT_SKY,
            horizon_softness = sky.HorizonSoftness,
            sample = sample,
        };
        if (sky.Anchor == SunAnchor.StylizedBackdrop) environment.flags |= (uint)KHAOZ_RENDER_ENVIRONMENT_STYLIZED_ANCHOR;
        if (sky.Horizon == SkyHorizon.World && sky.Anchor == SunAnchor.World)
            environment.flags |= (uint)KHAOZ_RENDER_ENVIRONMENT_WORLD_HORIZON;
        if (NativeFrameMath.FusedTransforms != 0) environment.flags |= (uint)KHAOZ_RENDER_ENVIRONMENT_FUSED_TRANSFORMS;
        Write(environment.sky_horizon, Rgb(sky.HorizonColor));
        Write(environment.sky_zenith, Rgb(sky.ZenithColor));
        Write(environment.sky_ground, Rgb(sky.GroundColor));

        Span<khaoz_render_sky_disc> discs = environment.discs;
        int count = 0;
        if (sky.SunEnabled)
        {
            environment.flags |= (uint)KHAOZ_RENDER_ENVIRONMENT_PRIMARY_DISC;
            if (sky.SunDirectionOverride is null) environment.flags |= (uint)KHAOZ_RENDER_ENVIRONMENT_OPPOSITE_PRIMARY;
            discs[count++] = PackDisc(new SkyDisc
            {
                Direction = sky.SunDirectionOverride ?? post.LightDirection,
                Color = sky.SunColor,
                Radius = sky.SunRadius,
                HaloStrength = sky.HaloStrength,
                HaloFalloff = sky.HaloFalloff,
            });
        }
        foreach (var disc in sky.ExtraDiscs)
        {
            if (count == discs.Length) break;
            if (disc.Color.A <= 0f) continue;
            discs[count++] = PackDisc(disc);
        }
        environment.disc_count = (uint)count;

        if (post.Atmosphere.Enabled)
        {
            environment.flags |= (uint)KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE;
            environment.atmosphere = PackSettings(post.Atmosphere);
            environment.sample = Evaluate(post, absoluteEyeY);
        }
        return environment;
    }

    private static khaoz_render_sky_disc PackDisc(in SkyDisc disc)
    {
        var packed = new khaoz_render_sky_disc
        {
            radius = disc.Radius,
            halo_strength = disc.HaloStrength,
            halo_falloff = disc.HaloFalloff,
        };
        Write(packed.direction, disc.Direction);
        Write(packed.color, disc.Color.ToVector4());
        return packed;
    }

    private static khaoz_render_atmosphere_settings PackSettings(AtmosphereSettings settings)
    {
        var packed = new khaoz_render_atmosphere_settings
        {
            planet_radius_km = settings.PlanetRadiusKm,
            atmosphere_height_km = settings.AtmosphereHeightKm,
            world_units_per_km = settings.WorldUnitsPerKilometre,
            aerial_distance_scale = settings.AerialDistanceScale,
            ground_albedo = settings.GroundAlbedo,
            haze_density = settings.HazeDensityPerKm,
            haze_scale_height = settings.HazeScaleHeightKm,
            ozone_width = settings.OzoneWidthKm,
            sun_illuminance = settings.SunIlluminance,
            sun_radius = settings.SunAngularRadiusRadians,
            aerial_onset_distance = settings.AerialOnsetDistance,
            aerial_shadow_samples = (uint)settings.AerialShadowSamples,
        };
        Write(packed.rayleigh, new Vector4(settings.RayleighScatteringPerKm, settings.RayleighScaleHeightKm));
        Write(packed.mie, new Vector4(settings.MieScatteringPerKm, settings.MieExtinctionPerKm,
            settings.MieScaleHeightKm, settings.MieAnisotropy));
        Write(packed.ozone, new Vector4(settings.OzoneAbsorptionPerKm, settings.OzoneCenterKm));
        Write(packed.floors, new Vector4(settings.AmbientScale, settings.FillScale, settings.NightAmbientFloor,
            settings.NightSkyFloor));
        Write(packed.night_tint, settings.NightTint);
        return packed;
    }

    private static khaoz_render_atmosphere_sample Evaluate(PixelPostProcessSettings post, float absoluteEyeY)
    {
        var settings = post.Atmosphere;
        var model = post.ResolveAtmosphereModel();
        var frame = AtmosphereRenderer.ResolveFrame(post, model, out var elevations);
        float height = settings.HeightKm(absoluteEyeY);
        var lighting = model.EvaluateLighting(height, frame);
        var fog = AtmosphereFogScattering.Evaluate(settings, model, frame, height, lighting.SunTransmittance,
            lighting.MoonTransmittance);
        var (sin, cos) = AtmosphereFogSampling.HorizonSinCos(
            settings.PlanetRadiusKm + (double)MathF.Max(height, 0f), settings.PlanetRadiusKm);
        bool directional = post.IndirectDiffuse != IndirectDiffuseMode.Uniform;

        var packed = new khaoz_render_atmosphere_sample
        {
            camera_height_km = height,
            moon_fraction = frame.MoonFraction,
            key_source = (uint)frame.KeySource,
            sun_elevation_degrees = elevations.X,
            moon_elevation_degrees = elevations.Y,
            key_visibility = frame.KeyVisibility,
        };
        Write(packed.sun_direction, frame.SunDirection);
        Write(packed.moon_direction, frame.MoonDirection);
        Write(packed.tint, frame.Tint);
        Write(packed.sun_transmission, new Vector4(lighting.SunTransmittance, frame.SunOpacity));
        Write(packed.moon_transmission, new Vector4(lighting.MoonTransmittance, frame.MoonOpacity));
        Write(packed.fog_scattering, new Vector4(fog.RayleighScattering, fog.MieScattering));
        Write(packed.fog_multiple_scattering, fog.MultipleScattering);
        Write(packed.fog_horizon, new Vector2((float)sin, (float)cos));
        Write(packed.key_color, new Vector4(lighting.Key, 1f));
        Write(packed.ambient_color, new Vector4(lighting.Ambient, 1f));
        Write(packed.fill_color, new Vector4(directional ? Vector3.Zero : lighting.Fill, 1f));
        Write(packed.horizon_color, new Vector4(lighting.Horizon, 1f));
        if (directional) WriteIrradiance(ref packed, model.EvaluateIrradiance(height, frame));
        return packed;
    }

    static void WriteIrradiance(ref khaoz_render_atmosphere_sample sample, IrradianceSH irradiance)
    {
        Span<float> lanes = sample.irradiance_rgb;
        var coefficients = MemoryMarshal.Cast<float, Vector3>(lanes);
        for (int i = 0; i < coefficients.Length; i++)
            coefficients[i] = irradiance.Coefficient(i);
    }

    internal static void PublishLighting(PixelPostProcessSettings post, in khaoz_render_environment_settings environment)
    {
        if ((environment.flags & (uint)KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE) == 0) return;

        ref readonly var sample = ref environment.sample;
        post.LightColor = ReadColor(sample.key_color);
        post.AmbientColor = ReadColor(sample.ambient_color);
        post.FillLightColor = ReadColor(sample.fill_color);
        post.Water.HorizonColor = ReadColor(sample.horizon_color);
        post.AmbientIrradiance = new IrradianceSH(MemoryMarshal.Cast<float, Vector3>(sample.irradiance_rgb));
    }

    private static Color ReadColor(ReadOnlySpan<float> lanes) => new(lanes[0], lanes[1], lanes[2], lanes[3]);
    private static Vector3 Rgb(Color color) => new(color.R, color.G, color.B);

    private static void Write<T>(Span<float> target, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
}
