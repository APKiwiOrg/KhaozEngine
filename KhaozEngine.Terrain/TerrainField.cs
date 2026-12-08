using System;
using System.Numerics;
using static KhaozEngine.Native.Interop.khaoz_terrain_field_channels;

namespace KhaozEngine.Terrain;

/// <summary>Samples biome shape, analytic noise, ordered features and authored sculpt from one terrain document.</summary>
public sealed class TerrainField
{
    private readonly TerrainConfig _config;

    public TerrainField(TerrainConfig config) : this(config, null) { }

    /// <summary>Builds a field with an optional authored sculpt layer.</summary>
    public TerrainField(TerrainConfig config, TerrainSculpt? sculpt)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        View = new TerrainNativeView(_config, sculpt);
    }

    internal TerrainNativeView View { get; }

    /// <summary>The field's current water level.</summary>
    public float WaterLevel => View.Sample(0, 0, KHAOZ_TERRAIN_WATER_LEVEL).water_level;

    /// <summary>Publishes a sculpt snapshot for subsequent samples.</summary>
    public void SetSculpt(TerrainSculpt? sculpt) => View.SetSculpt(sculpt);

    /// <summary>Samples the composited ground height at the given world point.</summary>
    public float SampleHeight(float x, float z)
    {
        using var document = View.Handle.Borrow();
        return View.Prepare(document.Token, out TerrainSculpt? sculpt)
            ? SampleExtensionHeight(sculpt, x, z)
            : TerrainNativeView.Sample(document.Token, x, z, KHAOZ_TERRAIN_HEIGHT).height;
    }

    /// <summary>Samples the central-difference normal with a 1 m step or the attached sculpt cell size.</summary>
    public Vector3 SampleNormal(float x, float z)
    {
        using var document = View.Handle.Borrow();
        return View.Prepare(document.Token, out TerrainSculpt? sculpt)
            ? TerrainManagedExtensions.SampleNormal(View, _config, sculpt, x, z)
            : TerrainNativeView.ToManaged(TerrainNativeView.Sample(document.Token, x, z, KHAOZ_TERRAIN_NORMAL).normal);
    }

    internal float SampleExtensionHeight(TerrainSculpt? sculpt, float x, float z) =>
        TerrainManagedExtensions.SampleHeight(View, _config, sculpt, x, z);

    internal Vector3 SampleExtensionNormal(TerrainSculpt? sculpt, float x, float z) =>
        TerrainManagedExtensions.SampleNormal(View, _config, sculpt, x, z);

    /// <summary>Samples the dominant biome at the given world point.</summary>
    public BiomeId SampleBiome(float x, float z) => (BiomeId)View.Sample(x, z, KHAOZ_TERRAIN_DOMINANT).weights.dominant;

    /// <summary>Samples the biome shares and the dominant band at the given world point.</summary>
    public BiomeWeights SampleBiomeWeights(float x, float z)
    {
        var weights = View.Sample(x, z, KHAOZ_TERRAIN_WEIGHTS).weights;
        ReadOnlySpan<float> shares = weights.shares;
        return new BiomeWeights(shares, (BiomeId)weights.dominant);
    }
}
