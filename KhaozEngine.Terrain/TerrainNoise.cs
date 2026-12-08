using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

/// <summary>Stateless coordinate-hash noise with portable float results.</summary>
public static class TerrainNoise
{
    /// <summary>Clamped Hermite smoothstep.</summary>
    public static float SmoothStep(float a, float b, float x) => khaoz_terrain_smooth_step(a, b, x);

    /// <summary>Deterministic hash of an integer lattice point and seed.</summary>
    public static float Hash2(int gx, int gz, int seed) => khaoz_terrain_hash2(gx, gz, seed);

    /// <summary>Bilinearly interpolated value noise with smoothstep fade.</summary>
    public static float ValueNoise(float x, float z, int seed) => khaoz_terrain_value_noise(x, z, seed);

    /// <summary>Signed fractional Brownian motion normalized by the octave weights.</summary>
    public static float Fbm(float x, float z, int seed, int octaves = 4, float lacunarity = 2f, float gain = 0.5f)
        => khaoz_terrain_fbm(x, z, seed, octaves, lacunarity, gain);

    /// <summary>Absolute octave noise normalized by the octave weights.</summary>
    public static float Turbulence(float x, float z, int seed, int octaves = 4, float lacunarity = 2f, float gain = 0.5f)
        => khaoz_terrain_turbulence(x, z, seed, octaves, lacunarity, gain);
}
