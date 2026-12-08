using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Terrain
{
    /// <summary>One scattered prop instance: which kit <see cref="Id"/>, the world position (<see cref="X"/>,
    /// <see cref="Y"/>, <see cref="Z"/> with Y from the field), and the per-instance <see cref="Scale"/>,
    /// <see cref="Yaw"/> (radians), and <see cref="Variant"/> (the chosen kind index). Render-free placement
    /// data - the 3D arm (KhaozEngine.Terrain.Render3D) turns it into instanced draws.</summary>
    public readonly struct PropPlacement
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

    /// <summary>One weighted kit id in a biome's kind mix.</summary>
    public readonly struct PropKind
    {
        public string Id { get; }
        public float Weight { get; }
        public PropKind(string id, float weight) { Id = id; Weight = weight; }
    }

    /// <summary>Per-biome scatter rule: how densely to place (the keep probability) and which weighted kit ids to
    /// pick from. A cell whose dominant biome has no rule places nothing.</summary>
    public sealed class BiomeScatterRule
    {
        public BiomeId Biome;
        /// <summary>Keep probability per candidate cell, 0..1 (the greybox <c>forest_keep</c>).</summary>
        public float Density = 0.55f;
        public PropKind[] Kinds = Array.Empty<PropKind>();
    }

    /// <summary>An axis-aligned XZ query window for <see cref="PropScatter.Generate"/>. Cells are included by their
    /// (un-jittered) centre using half-open intervals [Min, Max), so tiling the world into adjacent areas
    /// produces each cell exactly once (streaming-ready).</summary>
    public readonly struct RectArea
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

    /// <summary>A region-scoped tweak to scatter behaviour: inside <see cref="Area"/> the biome rule's density is
    /// multiplied by <see cref="DensityMultiplier"/> (clamped to 0..1) and, when <see cref="Kinds"/> is non-empty,
    /// the rule's kind mix is replaced. The first override (list order) containing a candidate applies. Stateless
    /// per candidate, so tiling invariance holds.</summary>
    public sealed class ScatterOverride
    {
        public IArea2D? Area;
        public float DensityMultiplier = 1f;
        /// <summary>Replacement kind mix inside the area; null or empty keeps the biome rule's kinds.</summary>
        public PropKind[]? Kinds;
    }

    /// <summary>Data-driven inputs for <see cref="PropScatter.Generate"/>: a jittered grid with per-biome density +
    /// kind mix, exclusions (below water / inside a clearing radius / above a height cap), and per-instance
    /// scale/yaw/variant from independent coordinate hashes. <see cref="ForestRing"/> reproduces the greybox
    /// clearing's forest ring (tools/blender/make_clearing_greybox.py).</summary>
    public sealed class ScatterConfig
    {
        public int Seed = 1337;
        /// <summary>Grid spacing in metres (the greybox <c>forest_step_m</c> = 4.5).</summary>
        public float CellSize = 4.5f;
        /// <summary>Max per-cell positional jitter in metres (the greybox uniform(-1.6, 1.6)).</summary>
        public float Jitter = 1.6f;
        /// <summary>Radius (m) around <see cref="ClearingCenter"/> kept free of props (the open clearing/road).</summary>
        public float ClearingRadius = 26f;
        public Vector2 ClearingCenter = Vector2.Zero;
        /// <summary>Skip candidates whose ground height exceeds this (keeps props off the mountain); null = no cap.</summary>
        public float? MaxHeight = 6f;
        public float ScaleMin = 0.8f;
        public float ScaleMax = 1.35f;
        public BiomeScatterRule[] Biomes = Array.Empty<BiomeScatterRule>();

        /// <summary>Regions kept free of props, tested against each candidate's jittered (x, z). Generalizes the
        /// single ClearingRadius disc (which keeps working); map documents author these as exclusion shapes.
        /// Default empty. Must be the same set on every query for tiling invariance to hold.</summary>
        public IArea2D[] Exclusions = Array.Empty<IArea2D>();

        /// <summary>Region-scoped density/kind overrides, first match wins. Default empty. Must be the same set on
        /// every query for tiling invariance to hold.</summary>
        public ScatterOverride[] Overrides = Array.Empty<ScatterOverride>();

        /// <summary>Defaults reproducing the greybox forest ring: a single Meadow rule (density 0.55) over the
        /// committed CC0 kit (pines dominant, oaks fewer, rocks sparse), clearing radius 26 m, off-mountain at
        /// height &gt; 6 m, scale 0.8..1.35.</summary>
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

    /// <summary>Inputs for <see cref="PropScatter.GenerateCompanions"/>: rings each matching host prop with a few
    /// small-foliage instances, so trees are dressed at the base instead of standing on bare ground. A host matches
    /// when its <see cref="PropPlacement.Id"/> is in <see cref="HostKinds"/>, or when <see cref="HostKinds"/> is
    /// empty (empty means every host placement matches). Every value (count, ring angle/radius, kind, scale, yaw)
    /// hashes off the host's centimetre-quantized world XZ + per-channel salts, so it is deterministic and
    /// tiling-invariant (the host set is tiling-invariant and each host maps independently to its companions).
    /// A companion id registers a static collider when the chunk sink's shape map contains that id.</summary>
    public sealed class CompanionConfig
    {
        public int Seed = 1337;
        /// <summary>Host ids that spawn companions (e.g. the tree kit ids). An empty or absent list means every host
        /// placement matches (all host kinds). A populated list filters exactly: a host whose Id is not listed
        /// spawns none.</summary>
        public string[] HostKinds = Array.Empty<string>();
        /// <summary>Weighted companion kit ids (bush / fern / ...).</summary>
        public PropKind[] Kinds = Array.Empty<PropKind>();
        public int CountMin = 2;
        public int CountMax = 4;
        /// <summary>Ring offset from the host base, metres.</summary>
        public float RadiusMin = 0.6f;
        public float RadiusMax = 1.8f;
        public float ScaleMin = 0.7f;
        public float ScaleMax = 1.1f;
        /// <summary>Skip a companion whose resampled ground height exceeds this (same off-mountain exclusion as
        /// the host layer); null = no cap.</summary>
        public float? MaxHeight;
    }

    /// <summary>Deterministic coordinate-hash prop scatter over the analytic terrain field. Every placement for a
    /// grid cell depends only on (cell, seed) - never on call order or which neighbouring cells are queried - so
    /// <see cref="Generate"/> over a large area equals the union of <see cref="Generate"/> over its tiles
    /// (streaming-ready). Render-free: it needs only the field's height/biome/water and the shared
    /// <see cref="TerrainNoise.Hash2"/>.</summary>
    public static class PropScatter
    {
        // Independent hash channels (XOR salts) so position-jitter, density, kind, scale, and yaw are uncorrelated.
        /// <summary>Generates placements for cell centres inside the half-open area.</summary>
        public static IReadOnlyList<PropPlacement> Generate(TerrainField field, ScatterConfig config, RectArea area)
        {
            ArgumentNullException.ThrowIfNull(field);
            ArgumentNullException.ThrowIfNull(config);
            if (config.CellSize <= 0f)
                throw new ArgumentException("ScatterConfig.CellSize must be positive.", nameof(config));

            return TerrainNativeScatter.Generate(field, config, area);
        }

        /// <summary>Generates companions around the matching hosts in input order.</summary>
        public static IReadOnlyList<PropPlacement> GenerateCompanions(
            TerrainField field, IReadOnlyList<PropPlacement> hosts, CompanionConfig config)
        {
            ArgumentNullException.ThrowIfNull(field);
            ArgumentNullException.ThrowIfNull(hosts);
            ArgumentNullException.ThrowIfNull(config);

            return TerrainNativeScatter.GenerateCompanions(field, hosts, config);
        }
    }
}
