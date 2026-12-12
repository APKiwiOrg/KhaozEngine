using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal sealed unsafe class TerrainNativeConfiguration(TerrainConfig config)
{
    private readonly BiomeBand[] _bands = config.Biomes is { Length: > 0 } bands ? bands : [];

    internal bool IsCurrent(Publication current)
    {
        var inputs = ReadInputs();
        return ManagedInputsMatch(current, inputs) && NativeInputsMatch(current.Native, inputs);
    }

    internal Publication Capture(Publication? current)
    {
        var inputs = ReadInputs();
        if (current is not null && NativeInputsMatch(current.Native, inputs))
            return ManagedInputsMatch(current, inputs)
                ? current
                : new(current.Native, inputs.Features, inputs.HasExtensions);

        return new(Pack(inputs), inputs.Features, inputs.HasExtensions);
    }

    private static bool ManagedInputsMatch(Publication current, Inputs inputs) =>
        current.HasExtensions == inputs.HasExtensions && ReferenceEquals(current.Features, inputs.Features);

    private Inputs ReadInputs()
    {
        ITerrainFeature[] features = config.Features ?? [];
        bool hasExtensions = Array.Exists(features, static feature => !TerrainFeatureInterop.IsBuiltIn(feature));
        var settings = new khaoz_terrain_config_desc
        {
            byte_size = (uint)sizeof(khaoz_terrain_config_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            seed = config.Seed,
            detail_octaves = config.DetailOctaves,
            water_level = config.WaterLevel,
            biome_blend = config.BiomeBlend,
            gentle_frequency = config.GentleFrequency,
            gentle_amplitude = config.GentleAmplitude,
            detail_frequency = config.DetailFrequency,
            band_count = (uint)_bands.Length,
            feature_count = hasExtensions ? 0u : (uint)features.Length,
        };
        return new(settings, features, hasExtensions);
    }

    private bool NativeInputsMatch(NativeConfiguration current, Inputs inputs) =>
        SameBits(current.Settings, inputs.Settings) &&
        BandsMatch(current.Bands) && FeaturesMatch(current, inputs.NativeFeatures);

    private bool BandsMatch(ReadOnlySpan<khaoz_terrain_biome_band> published)
    {
        for (int i = 0; i < _bands.Length; i++)
            if (!SameBits(published[i], Describe(_bands[i])))
                return false;
        return true;
    }

    private static bool FeaturesMatch(NativeConfiguration current, ReadOnlySpan<ITerrainFeature> features)
    {
        var publishedFeatures = current.Features;
        var publishedPasses = current.Passes;
        int offset = 0;
        for (int i = 0; i < features.Length; i++)
        {
            ITerrainFeature feature = features[i];
            ReadOnlySpan<RimPass> passes = TerrainFeatureInterop.Passes(feature);
            if (!SameBits(publishedFeatures[i], TerrainFeatureInterop.Describe(feature, offset)))
                return false;
            foreach (RimPass pass in passes)
            {
                if (!SameBits(publishedPasses[offset], TerrainFeatureInterop.Describe(pass)))
                    return false;
                offset++;
            }
        }
        return true;
    }

    private NativeConfiguration Pack(Inputs inputs)
    {
        var nativeBands = new khaoz_terrain_biome_band[_bands.Length];
        for (int i = 0; i < _bands.Length; i++)
            nativeBands[i] = Describe(_bands[i]);

        var features = inputs.NativeFeatures;
        var nativeFeatures = new khaoz_terrain_feature[features.Length];
        var passes = new List<khaoz_terrain_rim_pass>();
        for (int i = 0; i < features.Length; i++)
        {
            ITerrainFeature feature = features[i];
            nativeFeatures[i] = TerrainFeatureInterop.Describe(feature, passes.Count);
            foreach (RimPass pass in TerrainFeatureInterop.Passes(feature))
                passes.Add(TerrainFeatureInterop.Describe(pass));
        }
        khaoz_terrain_rim_pass[] nativePasses = passes.ToArray();

        return new(inputs.Settings, nativeBands, nativeFeatures, nativePasses);
    }

    private static khaoz_terrain_biome_band Describe(BiomeBand band) => new()
    {
        start = band.Start,
        end = band.End,
        base_height = band.BaseHeight,
        hill_amplitude = band.HillAmplitude,
        biome = (byte)band.Biome,
    };

    private static bool SameBits<T>(in T left, in T right) where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in left)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in right)));

    private readonly record struct Inputs(khaoz_terrain_config_desc Settings, ITerrainFeature[] Features, bool HasExtensions)
    {
        internal ReadOnlySpan<ITerrainFeature> NativeFeatures => HasExtensions ? [] : Features;
    }

    internal sealed record Publication(NativeConfiguration Native, ITerrainFeature[] Features, bool HasExtensions);

    internal sealed class NativeConfiguration(khaoz_terrain_config_desc settings,
        khaoz_terrain_biome_band[] bands, khaoz_terrain_feature[] features, khaoz_terrain_rim_pass[] passes)
    {
        internal khaoz_terrain_config_desc Settings { get; } = settings;
        internal ReadOnlySpan<khaoz_terrain_biome_band> Bands => bands;
        internal ReadOnlySpan<khaoz_terrain_feature> Features => features;
        internal ReadOnlySpan<khaoz_terrain_rim_pass> Passes => passes;

        internal void Publish(ulong token, bool requiresManagedSampling)
        {
            var desc = Settings;
            desc.requires_managed_sampling = requiresManagedSampling ? 1u : 0u;
            fixed (khaoz_terrain_biome_band* bandsPointer = bands)
            fixed (khaoz_terrain_feature* featuresPointer = features)
            fixed (khaoz_terrain_rim_pass* passesPointer = passes)
            {
                desc.bands = bandsPointer;
                desc.features = featuresPointer;
                desc.passes = passesPointer;
                desc.pass_count = (uint)passes.Length;
                TerrainNativeView.Check(khaoz_terrain_set_config(token, &desc));
            }
        }
    }
}
