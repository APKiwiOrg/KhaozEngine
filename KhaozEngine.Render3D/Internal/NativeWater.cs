using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_environment_flags;
using static KhaozEngine.Native.Interop.khaoz_render_water_parts;

namespace KhaozEngine.Render3D.Internal;

/// <summary>One view's water rows, borrowed from <see cref="NativeWaterCapture"/> until its next capture.</summary>
internal readonly ref struct NativeWater(in khaoz_render_water_settings settings,
    ReadOnlySpan<khaoz_render_water_look> looks, ReadOnlySpan<khaoz_render_water_plane> planes,
    ReadOnlySpan<khaoz_render_water_focus_axes> focusAxes, in khaoz_render_water_bathymetry bathymetry,
    ReadOnlySpan<khaoz_render_water_optics> optics, in khaoz_render_water_caustic_view caustics, bool throwsCaustics,
    bool dimsReceivers, ReadOnlySpan<khaoz_render_water_surface> surfaces)
{
    internal readonly ref readonly khaoz_render_water_settings Settings = ref settings;
    internal readonly ReadOnlySpan<khaoz_render_water_look> Looks = looks;
    internal readonly ReadOnlySpan<khaoz_render_water_plane> Planes = planes;
    internal readonly ReadOnlySpan<khaoz_render_water_focus_axes> FocusAxes = focusAxes;
    internal readonly ref readonly khaoz_render_water_bathymetry Bathymetry = ref bathymetry;
    internal readonly ReadOnlySpan<khaoz_render_water_optics> Optics = optics;
    internal readonly ref readonly khaoz_render_water_caustic_view Caustics = ref caustics;
    /// <summary>Whether a queued body takes part in the caustics, in view or not.</summary>
    internal readonly bool ThrowsCaustics = throwsCaustics;
    /// <summary>Whether a queued body dims the key light on lit receivers inside it.</summary>
    internal readonly bool DimsReceivers = dimsReceivers;
    internal readonly ReadOnlySpan<khaoz_render_water_surface> Surfaces = surfaces;
    readonly bool _queued = settings.parts != 0;

    internal bool IsEmpty => !_queued;
    internal bool HasBathymetry => _queued && Bathymetry.field_key != 0;
    internal bool HasOcean => _queued && Settings.ocean.spectrum_key != 0;
}

internal sealed partial class NativeWaterCapture
{
    readonly Dictionary<WaterLook, uint> _numbers = new(ReferenceEqualityComparer.Instance);
    readonly WaterSettings _effective = new();
    readonly List<khaoz_render_water_look> _looks = [];
    readonly List<khaoz_render_water_plane> _planes = [];
    readonly List<khaoz_render_water_focus_axes> _focusAxes = [];
    readonly List<khaoz_render_water_optics> _optics = [];
    khaoz_render_water_settings _settings;
    khaoz_render_water_bathymetry _bathymetry;
    khaoz_render_water_caustic_view _caustics;
    uint? _sceneLook;
    bool _throwsCaustics, _dimsReceivers;

    internal NativeWater Capture(ReadOnlySpan<WaterPlane> planes, ReadOnlySpan<BoundedWaterDraw> bounded, in FrameView view, Vector3 eye,
        PixelPostProcessSettings post, in khaoz_render_environment_settings environment)
    {
        _looks.Clear();
        _planes.Clear();
        _focusAxes.Clear();
        _optics.Clear();
        _surfaces.Clear();
        _settings = default;
        _bathymetry = default;
        _caustics = default;
        _throwsCaustics = _dimsReceivers = false;
        if (!planes.IsEmpty || !bounded.IsEmpty)
        {
            _settings = PackSettings(in view, post);
            if (!planes.IsEmpty) Require(KHAOZ_RENDER_WATER_PLANES);
            if (!bounded.IsEmpty) Require(KHAOZ_RENDER_WATER_BOUNDED);
            if (post.Water.Bathymetry is { } bathymetry)
            {
                Require(KHAOZ_RENDER_WATER_BATHYMETRY);
                _bathymetry = PackBathymetry(bathymetry);
            }
            try
            {
                foreach (ref readonly var plane in planes) Add(in plane, view.RenderOrigin, eye, post.Water, in environment);
                foreach (ref readonly var surface in bounded) AddSurface(in surface, view.RenderOrigin, post.Water, in environment);
            }
            finally
            {
                _numbers.Clear();
                _sceneLook = null;
            }
            if (_throwsCaustics) _caustics = PackCausticView(in view);
            if (Requires(KHAOZ_RENDER_WATER_OCEAN)) _settings.ocean = PackOcean(post.Water.SeaState);
        }
        return new(in _settings, CollectionsMarshal.AsSpan(_looks), CollectionsMarshal.AsSpan(_planes),
            CollectionsMarshal.AsSpan(_focusAxes), in _bathymetry, CollectionsMarshal.AsSpan(_optics), in _caustics,
            _throwsCaustics, _dimsReceivers, CollectionsMarshal.AsSpan(_surfaces));
    }

    void Require(khaoz_render_water_parts part) => _settings.parts |= (uint)part;

    bool Requires(khaoz_render_water_parts part) => (_settings.parts & (uint)part) != 0;

    void Add(in WaterPlane plane, Vector3 origin, Vector3 eye, WaterSettings scene,
        in khaoz_render_environment_settings environment)
    {
        uint optics = KhaozNative.KHAOZ_RENDER_WATER_NO_OPTICS;
        if (plane.Optics.IsBound)
        {
            Require(KHAOZ_RENDER_WATER_OPTICS);
            optics = (uint)_optics.Count;
            _optics.Add(PackOptics(plane.Optics));
        }
        uint focus = KhaozNative.KHAOZ_RENDER_WATER_NO_FOCUS, levels = 0;
        if (!WaterRenderer.UsesFlatQuad(in plane, scene))
        {
            if (scene.GridMode == WaterGridMode.Clipmap)
            {
                Require(KHAOZ_RENDER_WATER_CLIPMAP);
                // Throws for a plane whose edges are swapped, which managed refuses when it draws the clipmap.
                _ = WaterClipmap.ClampFocus(in plane, plane.CenterX, plane.CenterZ);
                levels = (uint)WaterRenderer.ClipmapLevels(in plane, scene);
            }
            else
            {
                focus = (uint)_focusAxes.Count;
                _focusAxes.Add(PackFocusAxes(in plane, origin, eye, scene.GridFocusBias));
            }
        }
        uint look = LookNumber(plane.Look, scene, in environment, out var added);
        if (added is not null)
        {
            bool throwsCaustics = WaterCausticPlan.Participates(in plane, added);
            _throwsCaustics |= throwsCaustics;
            _dimsReceivers |= added.UnderwaterSunlight || added.WaterColumnLight || throwsCaustics;
        }
        var row = new khaoz_render_water_plane
        {
            look = look, focus_axes = focus, clipmap_levels = levels, optics = optics,
            has_floor = plane.FloorY.HasValue ? 1u : 0u, floor_y = plane.FloorY.GetValueOrDefault(),
        };
        Write(row.center, new Vector3(plane.CenterX, plane.SurfaceY, plane.CenterZ));
        Write(row.half_extents, new Vector2(plane.HalfExtentX, plane.HalfExtentZ));
        _planes.Add(row);
    }

    /// <summary>The row of a look, and its resolved settings when this call added that row.</summary>
    uint LookNumber(WaterLook? look, WaterSettings scene, in khaoz_render_environment_settings environment, out WaterSettings? added)
    {
        uint next = (uint)_looks.Count;
        added = null;
        if (look is null)
        {
            if (_sceneLook is { } number) return number;
            _sceneLook = next;
        }
        else if (!_numbers.TryAdd(look, next)) return _numbers[look];

        var effective = added = look?.ResolveInto(_effective, scene) ?? scene;
        if (effective.WaveSource == WaterWaveSource.FftOcean) Require(KHAOZ_RENDER_WATER_OCEAN);
        if (effective.WaterColumnLight) Require(KHAOZ_RENDER_WATER_COLUMN_LIGHT);
        var row = PackLook(effective);
        if ((environment.flags & (uint)KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE) != 0)
            environment.sample.horizon_color[..].CopyTo(row.horizon_color);
        _looks.Add(row);
        return next;
    }

    static khaoz_render_water_settings PackSettings(in FrameView view, PixelPostProcessSettings post)
    {
        // The managed packing owns the palette, horizon and angle math, so its slot supplies the frame values.
        var frame = WaterRenderer.PackUbo(default, view.JitteredViewProjection, post.LightDirection, post.LightColor,
            default, post.Water, post.Sky, timeSeconds: 0f);
        var packed = new khaoz_render_water_settings
        {
            disc_count = (uint)frame.SkyParams.X,
            clipmap_cell_size = post.Water.ClipmapCellSize,
            clipmap_ring_cells = post.Water.ClipmapRingCells,
            clipmap_geomorph_band = post.Water.ClipmapGeomorphBand,
        };
        Write(packed.inverse_view_projection, frame.InvViewProj);
        Write(packed.light_direction, frame.LightDir);
        Write(packed.sky_horizon, frame.SkyHorizon);
        Write(packed.sky_zenith, frame.SkyZenith);
        Write(packed.sky_ground, frame.SkyGround);
        for (int i = 0; i < packed.disc_count; i++)
        {
            ref var disc = ref packed.discs[i];
            var direction = frame.SkyDiscDir[i];
            Write(disc.direction, new Vector3(direction.X, direction.Y, direction.Z));
            disc.radius = direction.W;
            Write(disc.color, frame.SkyDiscColor[i]);
            disc.halo_strength = frame.SkyDiscHalo[i].X;
            disc.halo_falloff = frame.SkyDiscHalo[i].Y;
        }
        Write(packed.ocean_focus, frame.FftFocus);
        Write(packed.ocean_rotation_cosine, frame.FftRotCos);
        Write(packed.ocean_rotation_sine, frame.FftRotSin);
        Write(packed.ocean_sector, frame.FftSector);
        return packed;
    }

    static khaoz_render_water_ocean PackOcean(WaterSeaState sea) => new()
    {
        spectrum_key = NativeOceanBake.Of(sea).Key,
        choppiness = MathF.Max(sea.Choppiness, 0f),
        depth_metres = sea.DepthMetres,
        foam_gain = MathF.Max(sea.FoamGain, 0f),
        foam_bias = sea.FoamJacobianBias,
        foam_dissipation = MathF.Max(sea.FoamDissipationPerSecond, 0f),
    };

    static khaoz_render_water_look PackLook(WaterSettings water)
    {
        var row = new khaoz_render_water_look
        {
            wave_scale = water.WaveScale,
            wave_speed = water.WaveSpeed,
            normal_strength = water.NormalStrength,
            wave_warp_strength = water.WaveWarpStrength,
            detail_fade_distance = water.DetailFadeDistance,
            distant_detail_scale = water.DistantDetailScale,
            shallow_depth = water.ShallowDepth,
            shore_fade_distance = water.ShoreFadeDistance,
            glint_strength = water.GlintStrength,
            glint_exponent = water.GlintExponent,
            opacity = water.Opacity,
            sky_reflection_strength = water.SkyReflectionStrength,
            sky_reflection_sun_strength = water.SkyReflectionSunStrength,
            glint_roughness = water.GlintRoughness,
            glint_distant_roughness = water.GlintDistantRoughness,
            swell_amplitude = water.SwellAmplitude,
            swell_wavelength = water.SwellWavelength,
            swell_direction = GerstnerWaves.DegreesToRadians(water.SwellDirectionDegrees),
            swell_spread = GerstnerWaves.DegreesToRadians(water.SwellSpreadDegrees),
            swell_steepness = water.SwellSteepness,
            swell_speed = water.SwellSpeed,
            swell_components = water.SwellComponents,
            swell_seed = water.SwellSeed,
            foam_strength = water.FoamStrength,
            foam_crest_coverage = water.FoamCrestCoverage,
            foam_shore_width = water.FoamShoreWidth,
            foam_pattern_scale = water.FoamPatternScale,
            ripple_components = water.RippleComponents,
            ripple_lacunarity = water.RippleLacunarity,
            ripple_gain = water.RippleGain,
            ripple_seed = water.RippleSeed,
            footprint_samples = water.FootprintSamples,
            variance_to_roughness = water.VarianceToRoughness,
            clipmap_band_limit_samples = water.ClipmapBandLimitSamples,
            shoaling_strength = water.ShoalingStrength,
            shoaling_depth_scale = water.ShoalingDepthScale,
            surf_strength = water.SurfStrength,
            surf_band_width = water.SurfBandWidth,
            surf_crest_bias = water.SurfCrestBias,
            surf_trail_width = water.SurfTrailWidth,
            surf_amplitude_collapse = water.SurfAmplitudeCollapse,
            wave_source = (uint)water.WaveSource,
            underwater_sunlight = water.UnderwaterSunlight ? 1u : 0u,
            underwater_penumbra_per_metre = water.UnderwaterPenumbraPerMetre,
            underwater_caustics = water.UnderwaterCaustics ? 1u : 0u,
            caustic_strength = water.CausticStrength,
            surf_breaker_index = water.SurfBreakerIndex,
        };
        Write(row.deep_color, water.DeepColor.ToVector4());
        Write(row.shallow_color, water.ShallowColor.ToVector4());
        Write(row.horizon_color, water.HorizonColor.ToVector4());
        Write(row.absorption, water.AbsorptionPerMetre.ToVector4());
        Write(row.foam_color, water.FoamColor.ToVector4());
        var column = default(WaterRenderer.WaterUbo);
        WaterColumnPacking.Pack(ref column, water);
        Write(row.column_extinction, column.ColumnExtinction);
        Write(row.column_scattering, column.ColumnScattering);
        Write(row.column_albedo, column.ColumnAlbedo);
        return row;
    }

    static khaoz_render_water_optics PackOptics(in WaterOpticsBinding binding)
    {
        var row = new khaoz_render_water_optics { field_key = NativeSceneAssets.OpticsKey(binding.Field) };
        Write(row.origin, binding.Origin);
        Write(row.size, binding.Size);
        return row;
    }

    static khaoz_render_water_bathymetry PackBathymetry(WaterBathymetry field)
    {
        var row = new khaoz_render_water_bathymetry { field_key = NativeBathymetryKey.Of(field) };
        Write(row.center, new Vector2(field.CenterX, field.CenterZ));
        Write(row.half_extents, new Vector2(field.HalfExtentX, field.HalfExtentZ));
        return row;
    }

    static khaoz_render_water_caustic_view PackCausticView(in FrameView view)
    {
        var packed = new khaoz_render_water_caustic_view();
        if (!Matrix4x4.Invert(view.ViewProjection, out var inverse)) return packed;
        packed.has_inverse = 1;
        Write(packed.inverse_view_projection, inverse);
        return packed;
    }

    static khaoz_render_water_focus_axes PackFocusAxes(in WaterPlane plane, Vector3 origin, Vector3 eye, float bias)
    {
        var axes = new khaoz_render_water_focus_axes();
        WarpAxis(axes.x, plane.CenterX - origin.X, plane.HalfExtentX, eye.X, bias);
        WarpAxis(axes.z, plane.CenterZ - origin.Z, plane.HalfExtentZ, eye.Z, bias);
        return axes;
    }

    static void WarpAxis(Span<float> lines, float centre, float halfExtent, float eye, float bias)
    {
        float min = centre - halfExtent, span = 2f * halfExtent;
        float focus = span > 1e-6f ? Math.Clamp((eye - min) / span, 0f, 1f) : .5f;
        for (int i = 0; i < lines.Length; i++)
            lines[i] = min + WaterMath.FocusWarp((float)i / (lines.Length - 1), focus, bias) * span;
    }

    static void Write<T>(Span<float> target, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
}
