using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen standing and stepping rules.</summary>
internal static partial class MovementOracle
{
    private const byte W = 0, E = 1, S = 2, N = 3, SW = 4, SE = 5, NW = 6, NE = 7;

    private const uint Blocked = 1, WallN = 2, WallE = 4, WallS = 8, WallW = 16,
        CornerNE = 32, CornerNW = 64, CornerSE = 128, CornerSW = 256, EveryBit = 0xffff;

    internal readonly record struct Offset(int Dx, int Dz);

    internal readonly record struct Map(Dictionary<MapOracle.RegionCoord, ushort[][]> Regions, int PlaneCount)
    {
        internal ushort Get(int x, int z, int plane) => MapOracle.Get(Regions, PlaneCount, x, z, plane);
    }

    internal static bool CanStand(Map map, int x, int z, int plane, int agentSize)
    {
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        for (int dz = 0; dz < agentSize; dz++)
            for (int dx = 0; dx < agentSize; dx++)
            {
                ushort f = map.Get(x + dx, z + dz, plane);
                if ((f & Blocked) != 0) return false;
                if (dx + 1 < agentSize && (f & WallE) != 0) return false;
                if (dz + 1 < agentSize && (f & WallN) != 0) return false;
                if (dx > 0 && (f & WallW) != 0) return false;
                if (dz > 0 && (f & WallS) != 0) return false;
            }
        return true;
    }

    internal static bool CanStep(Map map, int x, int z, int plane, byte dir, int agentSize)
    {
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        for (int dz = 0; dz < agentSize; dz++)
            for (int dx = 0; dx < agentSize; dx++)
                if (!CanStep1(map, x + dx, z + dz, plane, dir)) return false;
        if (agentSize == 1) return true;
        Offset delta = Delta(dir);
        return CanStand(map, x + delta.Dx, z + delta.Dz, plane, agentSize);
    }

    private static bool CanStep1(Map map, int x, int z, int plane, byte dir)
    {
        Offset delta = Delta(dir);
        int dx = delta.Dx, dz = delta.Dz;
        if (!IsDiagonal(dir)) return CanStepCardinal(map, x, z, plane, dir);

        ushort target = map.Get(x + dx, z + dz, plane);
        if ((target & Blocked) != 0) return false;
        if ((map.Get(x, z, plane) & OwnCorner(dir)) != 0 || (target & TargetCorner(dir)) != 0) return false;

        byte dirX = dx < 0 ? W : E;
        byte dirZ = dz < 0 ? S : N;
        return CanStepCardinal(map, x, z, plane, dirX)
            && CanStepCardinal(map, x, z, plane, dirZ)
            && CanStepCardinal(map, x + dx, z, plane, dirZ)
            && CanStepCardinal(map, x, z + dz, plane, dirX);
    }

    private static bool CanStepCardinal(Map map, int x, int z, int plane, byte dir)
    {
        Offset delta = Delta(dir);
        ushort here = map.Get(x, z, plane);
        if ((here & EdgeFlag(dir)) != 0) return false;
        ushort there = map.Get(x + delta.Dx, z + delta.Dz, plane);
        if ((there & Blocked) != 0) return false;
        return (there & EdgeFlag(Back(dir))) == 0;
    }

    private static uint OwnCorner(byte dir) => dir switch
    {
        NE => CornerNE,
        NW => CornerNW,
        SE => CornerSE,
        _ => CornerSW,
    };

    private static uint TargetCorner(byte dir) => dir switch
    {
        NE => CornerSW,
        NW => CornerSE,
        SE => CornerNW,
        _ => CornerNE,
    };

    private static byte Back(byte dir) => dir switch
    {
        W => E,
        E => W,
        N => S,
        _ => N,
    };

    private static uint EdgeFlag(byte d) => d switch
    {
        W => WallW,
        N => WallN,
        E => WallE,
        S => WallS,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    internal static Offset Delta(byte d) => d switch
    {
        W => new(-1, 0),
        E => new(1, 0),
        S => new(0, -1),
        N => new(0, 1),
        SW => new(-1, -1),
        SE => new(1, -1),
        NW => new(-1, 1),
        NE => new(1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    private static bool IsDiagonal(byte d) => d >= SW;
}
