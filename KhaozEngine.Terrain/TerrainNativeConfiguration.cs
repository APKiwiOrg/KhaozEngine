using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal sealed unsafe class TerrainNativeConfiguration(TerrainConfig config)
{
    private readonly BiomeBand[] _bands = config.Biomes is { Length: > 0 } bands ? bands : [];
    private khaoz_terrain_config_desc _published;
    private khaoz_terrain_biome_band[] _publishedBands = [];
    private khaoz_terrain_feature[] _publishedFeatures = [];
    private khaoz_terrain_rim_pass[] _publishedPasses = [];

    internal bool Synchronize(ulong token)
    {
        ITerrainFeature[] features = config.Features ?? [];
        bool hasExtensions = Array.Exists(features, static feature => !TerrainFeatureInterop.IsBuiltIn(feature));
        ReadOnlySpan<ITerrainFeature> nativeFeatures = hasExtensions ? [] : features;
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
        if (!SameBits(_published, settings) || !BandsMatch() || !FeaturesMatch(nativeFeatures))
            Publish(token, settings, nativeFeatures);
        return hasExtensions;
    }

    private bool BandsMatch()
    {
        for (int i = 0; i < _bands.Length; i++)
            if (!SameBits(_publishedBands[i], Describe(_bands[i])))
                return false;
        return true;
    }

    private bool FeaturesMatch(ReadOnlySpan<ITerrainFeature> features)
    {
        int offset = 0;
        for (int i = 0; i < features.Length; i++)
        {
            ITerrainFeature feature = features[i];
            ReadOnlySpan<RimPass> passes = TerrainFeatureInterop.Passes(feature);
            if (!SameBits(_publishedFeatures[i], TerrainFeatureInterop.Describe(feature, offset)))
                return false;
            foreach (RimPass pass in passes)
            {
                if (!SameBits(_publishedPasses[offset], TerrainFeatureInterop.Describe(pass)))
                    return false;
                offset++;
            }
        }
        return true;
    }

    private void Publish(ulong token, khaoz_terrain_config_desc settings, ReadOnlySpan<ITerrainFeature> features)
    {
        var nativeBands = new khaoz_terrain_biome_band[_bands.Length];
        for (int i = 0; i < _bands.Length; i++)
            nativeBands[i] = Describe(_bands[i]);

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

        var desc = settings;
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

        _published = settings;
        _publishedBands = nativeBands;
        _publishedFeatures = nativeFeatures;
        _publishedPasses = nativePasses;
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
}
