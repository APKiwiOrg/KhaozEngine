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
        return current.HasExtensions == inputs.HasExtensions && NativeInputsMatch(current, inputs);
    }

    internal Publication Synchronize(ulong token, Publication? current)
    {
        var inputs = ReadInputs();
        if (current is not null && NativeInputsMatch(current, inputs))
            return current.WithExtensions(inputs.HasExtensions);

        return Publish(token, inputs);
    }

    private Inputs ReadInputs()
    {
        ITerrainFeature[] features = config.Features ?? [];
        bool hasExtensions = Array.Exists(features, static feature => !TerrainFeatureInterop.IsBuiltIn(feature));
        ITerrainFeature[] nativeFeatures = hasExtensions ? [] : features;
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
            feature_count = (uint)nativeFeatures.Length,
        };
        return new(settings, nativeFeatures, hasExtensions);
    }

    private bool NativeInputsMatch(Publication current, Inputs inputs) =>
        SameBits(current.Settings, inputs.Settings) &&
        BandsMatch(current.Bands) && FeaturesMatch(current, inputs.NativeFeatures);

    private bool BandsMatch(ReadOnlySpan<khaoz_terrain_biome_band> published)
    {
        for (int i = 0; i < _bands.Length; i++)
            if (!SameBits(published[i], Describe(_bands[i])))
                return false;
        return true;
    }

    private static bool FeaturesMatch(Publication current, ReadOnlySpan<ITerrainFeature> features)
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

    private Publication Publish(ulong token, Inputs inputs)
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

        var desc = inputs.Settings;
        fixed (khaoz_terrain_biome_band* bandsPointer = nativeBands)
        fixed (khaoz_terrain_feature* featuresPointer = nativeFeatures)
        fixed (khaoz_terrain_rim_pass* passesPointer = nativePasses)
        {
            desc.bands = bandsPointer;
            desc.features = featuresPointer;
            desc.passes = passesPointer;
            desc.pass_count = (uint)nativePasses.Length;
            TerrainNativeView.Check(khaoz_terrain_set_config(token, &desc));
        }

        return new(inputs.Settings, inputs.HasExtensions, nativeBands, nativeFeatures, nativePasses);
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

    private readonly record struct Inputs(khaoz_terrain_config_desc Settings, ITerrainFeature[] NativeFeatures, bool HasExtensions);

    internal sealed class Publication(khaoz_terrain_config_desc settings, bool hasExtensions,
        khaoz_terrain_biome_band[] bands, khaoz_terrain_feature[] features, khaoz_terrain_rim_pass[] passes)
    {
        internal khaoz_terrain_config_desc Settings { get; } = settings;
        internal bool HasExtensions { get; } = hasExtensions;
        internal ReadOnlySpan<khaoz_terrain_biome_band> Bands => bands;
        internal ReadOnlySpan<khaoz_terrain_feature> Features => features;
        internal ReadOnlySpan<khaoz_terrain_rim_pass> Passes => passes;

        internal Publication WithExtensions(bool extensions) => HasExtensions == extensions
            ? this
            : new(Settings, extensions, bands, features, passes);
    }
}
