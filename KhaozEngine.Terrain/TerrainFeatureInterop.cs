using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal static class TerrainFeatureInterop
{
    internal static bool IsBuiltIn(ITerrainFeature? feature) =>
        feature is LakeFeature or RidgeFeature or FlattenFeature or RimFeature;

    internal static ReadOnlySpan<RimPass> Passes(ITerrainFeature feature) =>
        feature is RimFeature rim ? rim.Passes : default;

    internal static khaoz_terrain_feature Describe(ITerrainFeature feature, int passOffset) => feature switch
    {
        LakeFeature lake => lake.Describe(),
        RidgeFeature ridge => ridge.Describe(),
        FlattenFeature flatten => flatten.Describe(),
        RimFeature rim => rim.Describe(passOffset),
        _ => throw new InvalidOperationException("Only built-in features have a native descriptor."),
    };

    internal static khaoz_terrain_rim_pass Describe(RimPass pass) => new()
    {
        angle_radians = pass.AngleRadians,
        half_width = pass.HalfWidth,
        falloff = pass.Falloff,
    };

    internal static unsafe float Apply(khaoz_terrain_feature feature, float x, float z, float height,
        ReadOnlySpan<RimPass> passes = default)
    {
        Span<khaoz_terrain_rim_pass> records = passes.Length <= 32
            ? stackalloc khaoz_terrain_rim_pass[passes.Length]
            : new khaoz_terrain_rim_pass[passes.Length];
        for (int i = 0; i < records.Length; i++)
            records[i] = Describe(passes[i]);

        fixed (khaoz_terrain_rim_pass* recordsPointer = records)
        {
            float result;
            TerrainNativeView.Check(khaoz_terrain_apply_feature(&feature, recordsPointer, (uint)records.Length,
                x, z, height, &result));
            return result;
        }
    }
}
