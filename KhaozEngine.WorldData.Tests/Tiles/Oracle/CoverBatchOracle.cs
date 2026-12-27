using System;
using System.Numerics;
using KhaozEngine.Native;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen scan, decision and matrix of O's GroundCoverDistribution over the frozen sample, which KhaozEngine.Render.Tests also compiles.</summary>
internal static class CoverBatchOracle
{
    internal const int RegionSide = 64, Margin = 3;
    private const int MaxCandidateCount = 4_000_000;

    /// <summary>The settings of a layer that the sample does not read.</summary>
    internal readonly record struct Planting(int Seed, float Spacing, float ScaleMin, float ScaleMax, float RootOffset, float[] Weights);

    internal readonly record struct Area(float MinX, float MinZ, float MaxX, float MaxZ);

    /// <summary>The scanned addresses, the last ones included. An empty area has none.</summary>
    internal readonly record struct Lattice(int FirstX, int LastX, int FirstZ, int LastZ);

    internal readonly record struct Plant(Vector3 Position, Vector3 Normal, float Scale, float Yaw, float Rank, int Model);

    /// <summary>The far edges wrap, as an int does.</summary>
    internal static Area AreaOf(int originX, int originZ, float tileSize) => new(originX * tileSize, -(float)(originZ + RegionSide) * tileSize,
        (originX + RegionSide) * tileSize, -(float)originZ * tileSize);

    internal static Lattice Lay(Area area, float spacing)
    {
        if (area.MaxX < area.MinX || area.MaxZ < area.MinZ) throw new ArgumentException(null);
        if (area.MinX == area.MaxX || area.MinZ == area.MaxZ) return new(0, -1, 0, -1);
        int gxLo = Checked(Math.Floor(area.MinX / spacing - 0.5f));
        int gxHi = Checked(Math.Ceiling(area.MaxX / spacing + 0.5f));
        int gzLo = Checked(Math.Floor(area.MinZ / spacing - 0.5f));
        int gzHi = Checked(Math.Ceiling(area.MaxZ / spacing + 0.5f));
        long candidateWidth = (long)gxHi - gxLo + 1;
        long candidateHeight = (long)gzHi - gzLo + 1;
        if (candidateWidth > MaxCandidateCount || candidateHeight > MaxCandidateCount || candidateWidth > MaxCandidateCount / candidateHeight)
            throw new ArgumentException(null);
        return new(gxLo, gxHi, gzLo, gzHi);
    }

    private static int Checked(double value)
    {
        if (value < int.MinValue || value > int.MaxValue) throw new ArgumentException(null);
        return (int)value;
    }

    /// <summary>The ground of the surface has to cover the region and a margin to every side.</summary>
    internal static Plant[] Grow(Surface surface, Planting planting, Area area)
    {
        Lattice scan = Lay(area, planting.Spacing);
        var grown = new Plant[4];
        int count = 0;
        for (long z = scan.FirstZ; z <= scan.LastZ; z++)
            for (long x = scan.FirstX; x <= scan.LastX; x++)
            {
                float worldX = ((int)x + Hash01((int)x, (int)z, planting.Seed, 0x60B7A3D53B14C2A1UL) - 0.5f) * planting.Spacing;
                float worldZ = ((int)z + Hash01((int)x, (int)z, planting.Seed, 0x91E10DA5C79E7B1DUL) - 0.5f) * planting.Spacing;
                if (worldX < area.MinX || worldX >= area.MaxX || worldZ < area.MinZ || worldZ >= area.MaxZ) continue;
                Decision sample = SampleDetailed(surface, worldX, worldZ);
                if (sample.Density == 0f || Hash01((int)x, (int)z, planting.Seed, 0xD18A40B4F35062C7UL) >= sample.Density) continue;
                if (count == grown.Length) grown = Resized(grown, 2 * count);
                grown[count++] = Decide((int)x, (int)z, planting, new(worldX, sample.Height, worldZ), Vector3.Normalize(sample.Normal));
            }
        return Resized(grown, count);
    }

    private static Plant Decide(int x, int z, Planting planting, Vector3 surface, Vector3 normal)
    {
        float scale = planting.ScaleMin + Hash01(x, z, planting.Seed, 0x9C3C8D7E5F2A61B4UL) * (planting.ScaleMax - planting.ScaleMin);
        float yaw = Hash01(x, z, planting.Seed, 0x3D17F0A58C6B42E9UL) * MathF.Tau;
        return new(surface + normal * planting.RootOffset, normal, scale, yaw, Hash01(x, z, planting.Seed, 0xE2A86149B7D30C5FUL),
            PickModel(planting.Weights, Hash01(x, z, planting.Seed, 0xA4FBCB9528163E09UL)));
    }

    private static int PickModel(float[] weights, float pick)
    {
        float totalWeight = 0f;
        for (int i = 0; i < weights.Length; i++) totalWeight += weights[i];
        float target = pick * totalWeight;
        float running = 0f;
        for (int i = 0; i < weights.Length; i++)
        {
            running += weights[i];
            if (target < running) return i;
        }
        return weights.Length - 1;
    }

    private static float Hash01(int x, int z, int seed, ulong salt)
    {
        unchecked
        {
            ulong key = ((ulong)(uint)x << 32) | (uint)z;
            ulong value = key ^ ((ulong)(uint)seed * 0x9E3779B97F4A7C15UL) ^ salt;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            value ^= value >> 31;
            return (value >> 40) * (1f / 16_777_216f);
        }
    }

    private static Plant[] Resized(Plant[] plants, int length)
    {
        var copy = new Plant[length];
        for (int i = 0; i < length && i < plants.Length; i++) copy[i] = plants[i];
        return copy;
    }

    /// <summary>What a captured build keeps: footprints cut one tile outside the region, and the whole footprint of each door that reaches it.</summary>
    internal static Placed[] Captured(Placed[] objects, int originX, int originZ, Layer[] layers, float tileSize)
    {
        var kept = new Placed[2 * objects.Length];
        int count = 0;
        for (int i = 0; i < objects.Length; i++)
        {
            Placed o = objects[i];
            bool even = (o.Rotation & 1) == 0;
            int width = even ? o.SizeX : o.SizeZ, height = even ? o.SizeZ : o.SizeX;
            long west = Math.Max(o.X, originX - 1L), east = Math.Min((long)o.X + width, originX + RegionSide + 1L);
            long south = Math.Max(o.Z, originZ - 1L), north = Math.Min((long)o.Z + height, originZ + RegionSide + 1L);
            if (west < east && south < north)
                kept[count++] = o with
                {
                    X = (int)west, Z = (int)south, Rotation = 0, SizeX = (int)(east - west), SizeZ = (int)(north - south), Tags = null, ArchetypeTags = null,
                };
            if (DoorReaches(o, width, height, AreaOf(originX, originZ, tileSize), layers, tileSize)) kept[count++] = o with { Collision = 0, Roof = false };
        }
        var exact = new Placed[count];
        for (int i = 0; i < count; i++) exact[i] = kept[i];
        return exact;
    }

    private static bool DoorReaches(Placed door, int width, int height, Area area, Layer[] layers, float tileSize)
    {
        float x = (door.X + width * 0.5f) * tileSize, z = -(door.Z + height * 0.5f) * tileSize;
        double dx = x - Math.Clamp(x, area.MinX, area.MaxX);
        double dz = z - Math.Clamp(z, area.MinZ, area.MaxZ);
        for (int i = 0; i < layers.Length; i++)
        {
            float clearance = layers[i].DoorClearance;
            if (clearance > 0f && door.Plane == layers[i].Plane && dx * dx + dz * dz < (double)clearance * clearance) return true;
        }
        return false;
    }

    internal static Matrix4x4 Transform(Plant plant)
    {
        Vector3 normal = plant.Normal;
        Vector3 reference = MathF.Abs(normal.Y) > 0.999f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(reference, normal));
        Vector3 forward = Vector3.Normalize(Vector3.Cross(right, normal));
        var alignment = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            normal.X, normal.Y, normal.Z, 0f,
            forward.X, forward.Y, forward.Z, 0f,
            0f, 0f, 0f, 1f);
        float sin = PortableMath.Sin(plant.Yaw), cos = PortableMath.Cos(plant.Yaw);
        var turn = new Matrix4x4(cos, 0f, -sin, 0f, 0f, 1f, 0f, 0f, sin, 0f, cos, 0f, 0f, 0f, 0f, 1f);
        return Fused(Fused(Fused(Matrix4x4.CreateScale(plant.Scale), turn), alignment), Matrix4x4.CreateTranslation(plant.Position));
    }

    private static Matrix4x4 Fused(Matrix4x4 left, Matrix4x4 right)
    {
        Matrix4x4 product = default;
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
            {
                float sum = right[0, column] * left[row, 0];
                for (int term = 1; term < 4; term++) sum = MathF.FusedMultiplyAdd(right[term, column], left[row, term], sum);
                product[row, column] = sum;
            }
        return product;
    }
}
