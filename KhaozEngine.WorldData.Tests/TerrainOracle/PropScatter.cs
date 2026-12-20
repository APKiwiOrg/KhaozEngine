using KhaozEngine.Native;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal readonly struct PropPlacement
    {
        public string Id { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Scale { get; }
        public float Yaw { get; }
        public int Variant { get; }
        public PropPlacement(string id, float x, float y, float z, float scale, float yaw, int variant)
        {
            Id = id; X = x; Y = y; Z = z; Scale = scale; Yaw = yaw; Variant = variant;
        }
    }
    internal readonly struct PropKind
    {
        public string Id { get; }
        public float Weight { get; }
        public PropKind(string id, float weight) { Id = id; Weight = weight; }
    }
    internal sealed class BiomeScatterRule
    {
        public BiomeId Biome;
        public float Density = 0.55f;
        public PropKind[] Kinds = Array.Empty<PropKind>();
    }
    internal readonly struct RectArea
    {
        public float MinX { get; }
        public float MinZ { get; }
        public float MaxX { get; }
        public float MaxZ { get; }
        public RectArea(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ;
        }
    }
    internal sealed class ScatterOverride
    {
        public IArea2D? Area = null;
        public float DensityMultiplier = 1f;
        public PropKind[]? Kinds = null;
    }
    internal sealed class ScatterConfig
    {
        public int Seed = 1337;
        public float CellSize = 4.5f;
        public float Jitter = 1.6f;
        public float ClearingRadius = 26f;
        public Vector2 ClearingCenter = Vector2.Zero;
        public float? MaxHeight = 6f;
        public float ScaleMin = 0.8f;
        public float ScaleMax = 1.35f;
        public BiomeScatterRule[] Biomes = Array.Empty<BiomeScatterRule>();
        public IArea2D[] Exclusions = Array.Empty<IArea2D>();
        public ScatterOverride[] Overrides = Array.Empty<ScatterOverride>();
        public static ScatterConfig ForestRing(int seed = 1337) => new ScatterConfig
        {
            Seed = seed,
            CellSize = 4.5f,
            Jitter = 1.6f,
            ClearingRadius = 26f,
            ClearingCenter = Vector2.Zero,
            MaxHeight = 6f,
            ScaleMin = 0.8f,
            ScaleMax = 1.35f,
            Biomes = new[]
            {
                new BiomeScatterRule
                {
                    Biome = BiomeId.Meadow,
                    Density = 0.55f,
                    Kinds = new[]
                    {
                        new PropKind("pine_a", 0.26f),
                        new PropKind("pine_b", 0.20f),
                        new PropKind("pine_c", 0.16f),
                        new PropKind("oak_a", 0.12f),
                        new PropKind("oak_b", 0.10f),
                        new PropKind("rock_a", 0.09f),
                        new PropKind("rock_b", 0.07f),
                    },
                },
            },
        };
    }
    internal sealed class CompanionConfig
    {
        public int Seed = 1337;
        public string[] HostKinds = Array.Empty<string>();
        public PropKind[] Kinds = Array.Empty<PropKind>();
        public int CountMin = 2;
        public int CountMax = 4;
        public float RadiusMin = 0.6f;
        public float RadiusMax = 1.8f;
        public float ScaleMin = 0.7f;
        public float ScaleMax = 1.1f;
        public float? MaxHeight = null;
    }
    internal static class PropScatter
    {
        const int SaltJitterX = 0x1A2B3C4D;
        const int SaltJitterZ = 0x5E6F7081;
        const int SaltDensity = 0x2351F7A9;
        const int SaltKind = 0x77C0FFEE;
        const int SaltScale = 0x0BADF00D;
        const int SaltYaw = 0x13579BDF;
        const int SaltCompanionCount = 0x2C1B3A4D;
        const int SaltCompanionAngle = 0x6E5F7081;
        const int SaltCompanionRadius = 0x3461F8B2;
        const int SaltCompanionKind = 0x51C0FFEE;
        const int SaltCompanionScale = 0x1ADF00D5;
        const int SaltCompanionYaw = 0x24681357;
        public static IReadOnlyList<PropPlacement> Generate(TerrainField field, ScatterConfig config, RectArea area)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (config == null) throw new ArgumentNullException(nameof(config));

            float cs = config.CellSize;
            if (cs <= 0f) throw new ArgumentException("ScatterConfig.CellSize must be positive.", nameof(config));

            var result = new List<PropPlacement>();

            int gxLo = (int)MathF.Floor(area.MinX / cs);
            int gxHi = (int)MathF.Ceiling(area.MaxX / cs);
            int gzLo = (int)MathF.Floor(area.MinZ / cs);
            int gzHi = (int)MathF.Ceiling(area.MaxZ / cs);

            for (int gz = gzLo; gz <= gzHi; gz++)
            {
                float cz = gz * cs;
                if (cz < area.MinZ || cz >= area.MaxZ) continue;
                for (int gx = gxLo; gx <= gxHi; gx++)
                {
                    float cx = gx * cs;
                    if (cx < area.MinX || cx >= area.MaxX) continue;

                    float x = cx + Hash01(gx, gz, config.Seed, SaltJitterX) * 2f * config.Jitter - config.Jitter;
                    float z = cz + Hash01(gx, gz, config.Seed, SaltJitterZ) * 2f * config.Jitter - config.Jitter;

                    BiomeScatterRule? rule = RuleFor(config, field.SampleBiome(x, z));
                    if (rule == null || rule.Kinds.Length == 0) continue;

                    float density = rule.Density;
                    PropKind[] kinds = rule.Kinds;
                    ScatterOverride? ov = OverrideFor(config.Overrides, x, z);
                    if (ov != null)
                    {
                        density = Math.Clamp(density * ov.DensityMultiplier, 0f, 1f);
                        if (ov.Kinds is { Length: > 0 }) kinds = ov.Kinds;
                    }

                    if (Hash01(gx, gz, config.Seed, SaltDensity) >= density) continue;

                    float y = field.SampleHeight(x, z);
                    if (y < field.WaterLevel) continue;
                    if (config.MaxHeight is float cap && y > cap) continue;

                    float dx = x - config.ClearingCenter.X, dz = z - config.ClearingCenter.Y;
                    if (dx * dx + dz * dz < config.ClearingRadius * config.ClearingRadius) continue;

                    if (InExclusion(config.Exclusions, x, z)) continue;

                    int variant = PickKind(kinds, Hash01(gx, gz, config.Seed, SaltKind));
                    float scale = config.ScaleMin + Hash01(gx, gz, config.Seed, SaltScale) * (config.ScaleMax - config.ScaleMin);
                    float yaw = Hash01(gx, gz, config.Seed, SaltYaw) * MathF.Tau;

                    result.Add(new PropPlacement(kinds[variant].Id, x, y, z, scale, yaw, variant));
                }
            }
            return result;
        }
        public static IReadOnlyList<PropPlacement> GenerateCompanions(
            TerrainField field, IReadOnlyList<PropPlacement> hosts, CompanionConfig config)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (hosts == null) throw new ArgumentNullException(nameof(hosts));
            if (config == null) throw new ArgumentNullException(nameof(config));

            var result = new List<PropPlacement>();
            if (config.Kinds.Length == 0 || config.CountMax < config.CountMin)
                return result;

            int span = config.CountMax - config.CountMin + 1;

            for (int i = 0; i < hosts.Count; i++)
            {
                PropPlacement host = hosts[i];
                if (!IsHostKind(config.HostKinds, host.Id)) continue;
                int hx = (int)MathF.Round(host.X * 100f);
                int hz = (int)MathF.Round(host.Z * 100f);

                int count = config.CountMin + (int)(CompanionHash01(hx, hz, config.Seed, SaltCompanionCount, 0) * span);
                if (count > config.CountMax) count = config.CountMax;

                for (int j = 0; j < count; j++)
                {
                    float angle = CompanionHash01(hx, hz, config.Seed, SaltCompanionAngle, j) * MathF.Tau;
                    float radius = config.RadiusMin
                                   + CompanionHash01(hx, hz, config.Seed, SaltCompanionRadius, j) * (config.RadiusMax - config.RadiusMin);
                    float x = host.X + radius * PortableMath.Cos(angle);
                    float z = host.Z + radius * PortableMath.Sin(angle);

                    float y = field.SampleHeight(x, z);
                    if (config.MaxHeight is float cap && y > cap) continue;

                    int variant = PickKind(config.Kinds, CompanionHash01(hx, hz, config.Seed, SaltCompanionKind, j));
                    float scale = config.ScaleMin
                                  + CompanionHash01(hx, hz, config.Seed, SaltCompanionScale, j) * (config.ScaleMax - config.ScaleMin);
                    float yaw = CompanionHash01(hx, hz, config.Seed, SaltCompanionYaw, j) * MathF.Tau;

                    result.Add(new PropPlacement(config.Kinds[variant].Id, x, y, z, scale, yaw, variant));
                }
            }
            return result;
        }
        static bool IsHostKind(string[] hostKinds, string id)
        {
            if (hostKinds.Length == 0) return true;
            for (int i = 0; i < hostKinds.Length; i++)
                if (string.Equals(hostKinds[i], id, StringComparison.Ordinal)) return true;
            return false;
        }
        static float CompanionHash01(int hx, int hz, int seed, int salt, int j)
        {
            unchecked
            {
                int mixed = (int)((uint)(seed ^ salt) ^ ((uint)j * 0x9E3779B1u));
                return TerrainNoise.Hash2(hx, hz, mixed) * 0.5f + 0.5f;
            }
        }
        static float Hash01(int gx, int gz, int seed, int salt) => TerrainNoise.Hash2(gx, gz, seed ^ salt) * 0.5f + 0.5f;

        static BiomeScatterRule? RuleFor(ScatterConfig config, BiomeId biome)
        {
            BiomeScatterRule[] rules = config.Biomes;
            for (int i = 0; i < rules.Length; i++)
                if (rules[i].Biome == biome) return rules[i];
            return null;
        }

        static bool InExclusion(IArea2D[] exclusions, float x, float z)
        {
            for (int i = 0; i < exclusions.Length; i++)
                if (exclusions[i].Contains(x, z)) return true;
            return false;
        }

        static ScatterOverride? OverrideFor(ScatterOverride[] overrides, float x, float z)
        {
            for (int i = 0; i < overrides.Length; i++)
                if (overrides[i].Area is IArea2D a && a.Contains(x, z)) return overrides[i];
            return null;
        }
        static int PickKind(PropKind[] kinds, float u)
        {
            float total = 0f;
            for (int i = 0; i < kinds.Length; i++) total += MathF.Max(0f, kinds[i].Weight);
            if (total <= 0f) return 0;

            float t = u * total, acc = 0f;
            for (int i = 0; i < kinds.Length; i++)
            {
                acc += MathF.Max(0f, kinds[i].Weight);
                if (t < acc) return i;
            }
            return kinds.Length - 1;
        }
    }
}
