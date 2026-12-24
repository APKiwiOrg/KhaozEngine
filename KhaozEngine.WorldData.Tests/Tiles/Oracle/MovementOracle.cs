using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TileCollision standing and stepping over a payload of queries and ordered map patches.</summary>
internal static class MovementOracle
{
    internal const uint First = 16100, CanStandOperation = 3, CanStepOperation = 4;
    private const int RegionSize = 64, SceneSize = 8, SceneAnchor = 3, SceneRow = RegionSize / SceneSize;
    private const int Least = int.MinValue, Most = int.MaxValue, FreeRow = RegionSize - 5;
    private const byte W = 0, E = 1, S = 2, N = 3, SW = 4, SE = 5, NW = 6, NE = 7;
    private const uint Blocked = 1, WallN = 2, WallE = 4, WallS = 8, WallW = 16,
        CornerNE = 32, CornerNW = 64, CornerSE = 128, CornerSW = 256, EveryBit = 0xffff;

    internal readonly record struct Offset(int Dx, int Dz);

    /// <summary>One body alone on an eight tile square, with raw flags at offsets from its anchor.</summary>
    private readonly record struct Scene(int BodySize, uint[][] Flags);

    internal readonly record struct Map(Dictionary<MapOracle.RegionCoord, ushort[][]> Regions, int PlaneCount)
    {
        internal ushort Get(int x, int z, int plane) => MapOracle.Get(Regions, PlaneCount, x, z, plane);
    }

    internal static TileCommand[] Cases()
    {
        uint[] clear = MapOracle.Patch([], [MapOracle.Region(0, 0, MapOracle.Flags(0, 9, 9, Blocked))], [MapOracle.Key(0, 0)]);
        return
        [
            Cardinal(16100, W), Cardinal(16101, E), Cardinal(16102, S), Cardinal(16103, N),
            Diagonal(16104, SW), Diagonal(16105, SE), Diagonal(16106, NW), Diagonal(16107, NE),
            MapOracle.Case(16108, CanStandOperation, 1,
                [
                    Body(5, 5, 0, 0), Body(5, 5, 0, -1), Body(5, 5, 0, Least),
                    Body(9, 9, 0, 0), Body(64, 0, 0, 0), Body(5, 5, -1, 0),
                    Body(5, 5, 0, 1), Body(9, 9, 0, 1), Body(64, 0, 0, 1), Body(5, 5, -1, 1), Body(5, 5, 1, 1),
                ], clear),
            MapOracle.Case(16109, CanStepOperation, 1,
                [
                    Move(5, 5, 0, W, 0), Move(5, 5, 0, NE, -1), Move(5, 5, 0, SE, Least),
                    Move(64, 5, 0, N, 0), Move(5, 5, -1, S, 0),
                    Move(5, 5, 0, W, 1), Move(64, 5, 0, N, 1), Move(5, 5, -1, S, 1),
                ], clear),
            MapOracle.Case(16110, CanStepOperation, 1,
                [
                    Move(5, 5, 0, 8, 1), Move(5, 5, 0, 255, 2), Move(64, 5, 0, 8, 1), Move(5, 5, -1, 8, 1),
                    Move(5, 5, 0, 8, 0), Move(5, 5, 0, 255, -1),
                    Move(5, 5, 0, NE, 1), Move(5, 5, 0, NE, 2),
                ], clear),
            InternalEdge(16111, OpenMap()),
            InternalEdge(16112, OpenMap(), InnerWalls()),
            EnteringWall(16113, SeamMap()),
            EnteringWall(16114, SeamMap(), SeamMap(MapOracle.Flags(0, 9, 0, WallW))),
        ];
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        uint operation = MapOracle.Next(input, ref at);
        if (operation != CanStandOperation && operation != CanStepOperation) throw new InvalidOperationException();
        int planeCount = (int)MapOracle.Next(input, ref at), queryCount = (int)MapOracle.Next(input, ref at), queries = at;
        at += queryCount * (operation == CanStepOperation ? 5 : 4) * sizeof(uint);

        var map = new Map(new Dictionary<MapOracle.RegionCoord, ushort[][]>(), planeCount);
        var rows = new List<TileRow>();
        while (at < input.Payload.Length)
        {
            MapOracle.Apply(input, ref at, map.Regions, planeCount);
            for (int i = 0, from = queries; i < queryCount; i++)
            {
                TileRow[] answer = Answer(map, operation, input, ref from);
                for (int row = 0; row < answer.Length; row++) rows.Add(answer[row]);
            }
        }
        return rows.ToArray();
    }

    private static TileRow[] Answer(Map map, uint operation, in TileCommand input, ref int at)
    {
        int x = (int)MapOracle.Next(input, ref at), z = (int)MapOracle.Next(input, ref at), plane = (int)MapOracle.Next(input, ref at);
        byte direction = operation == CanStepOperation ? (byte)MapOracle.Next(input, ref at) : (byte)0;
        int size = (int)MapOracle.Next(input, ref at);
        try
        {
            bool allowed = operation == CanStepOperation
                ? CanStep(map, x, z, plane, direction, size) : CanStand(map, x, z, plane, size);
            return [new(1, TileFieldType.Bool, allowed ? 1u : 0u)];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static bool CanStand(Map map, int x, int z, int plane, int agentSize)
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

    private static TileCommand Cardinal(uint step, byte d)
    {
        Offset to = Delta(d);
        uint own = EdgeFlag(d), mirror = EdgeFlag(Back(d));
        bool alongX = to.Dx != 0;
        uint lane = alongX ? WallN : WallE, laneMirror = alongX ? WallS : WallW;
        bool negative = to.Dx + to.Dz < 0;
        int ahead = negative ? -1 : 2, behind = negative ? 1 : 0;
        return Matrix(step, d, mirror,
        [
            Sized(1),
            Sized(1, At(0, 0, own)),
            Sized(1, At(to.Dx, to.Dz, mirror)),
            Sized(1, At(to.Dx, to.Dz, Blocked)),
            Sized(1, At(0, 0, EveryBit & ~own), At(to.Dx, to.Dz, EveryBit & ~(Blocked | mirror))),
            Sized(2),
            Sized(2, InLane(alongX, behind, 1, own)),
            Sized(2, InLane(alongX, ahead, 0, lane)),
            Sized(2, InLane(alongX, ahead, 1, laneMirror)),
            Sized(2, InLane(alongX, behind, 0, lane), InLane(alongX, behind, 1, laneMirror)),
        ]);
    }

    private static TileCommand Diagonal(uint step, byte d)
    {
        Offset to = Delta(d);
        int dx = to.Dx, dz = to.Dz;
        byte dirX = dx < 0 ? W : E, dirZ = dz < 0 ? S : N;
        uint own = OwnCorner(d), mirror = TargetCorner(d);
        uint ownX = EdgeFlag(dirX), mirrorX = EdgeFlag(Back(dirX)), ownZ = EdgeFlag(dirZ), mirrorZ = EdgeFlag(Back(dirZ));
        return Matrix(step, d, mirror,
        [
            Sized(1),
            Sized(1, At(0, 0, own)), Sized(1, At(dx, dz, mirror)),
            Sized(1, At(0, 0, ownX)), Sized(1, At(dx, 0, mirrorX)),
            Sized(1, At(0, 0, ownZ)), Sized(1, At(0, dz, mirrorZ)),
            Sized(1, At(dx, 0, ownZ)), Sized(1, At(dx, dz, mirrorZ)),
            Sized(1, At(0, dz, ownX)), Sized(1, At(dx, dz, mirrorX)),
            Sized(1, At(dx, dz, Blocked)), Sized(1, At(dx, 0, Blocked)), Sized(1, At(0, dz, Blocked)),
            Sized(1, At(0, 0, EveryBit & ~(own | ownX | ownZ)), At(dx, 0, EveryBit & ~(Blocked | mirrorX | ownZ)),
                At(0, dz, EveryBit & ~(Blocked | mirrorZ | ownX)), At(dx, dz, EveryBit & ~(Blocked | mirror | mirrorX | mirrorZ))),
            Sized(2),
            Sized(2, At(1, 1, own)),
        ]);
    }

    /// <summary>Every scene, a step into absent storage, then a wrapping step that is open on plane 0 and walled on plane 1.</summary>
    private static TileCommand Matrix(uint step, byte d, uint limitWall, Scene[] scenes)
    {
        Offset to = Delta(d);
        int count = scenes.Length;
        var queries = new uint[count + 3][];
        for (int i = 0; i < count; i++) queries[i] = Move(AnchorX(i), AnchorZ(i), 0, d, scenes[i].BodySize);
        queries[count] = Move(BorderTile(to.Dx), BorderTile(to.Dz), 0, d, 1);
        int fromX = to.Dx > 0 ? Most : Least, fromZ = to.Dz > 0 ? Most : Least;
        queries[count + 1] = Move(fromX, fromZ, 0, d, 1);
        queries[count + 2] = Move(fromX, fromZ, 1, d, 1);
        return MapOracle.Case(step, CanStepOperation, 2, queries,
            WithLimits(scenes, fromX + to.Dx, fromZ + to.Dz, limitWall));
    }

    private static TileCommand InternalEdge(uint step, params uint[][] patches)
    {
        Scene[] scenes = StandingScenes(true);
        int count = scenes.Length;
        var queries = new uint[count + 2][];
        for (int i = 0; i < count; i++) queries[i] = Body(AnchorX(i), AnchorZ(i), 0, scenes[i].BodySize);
        queries[count] = Body(Most, Most, 0, 2);
        queries[count + 1] = Body(RegionSize - 1, FreeRow, 0, 2);
        return MapOracle.Case(step, CanStandOperation, 1, queries, patches);
    }

    private static Scene[] StandingScenes(bool walled) =>
    [
        Edited(walled, 2, At(0, 0, WallE)), Edited(walled, 2, At(1, 0, WallW)),
        Edited(walled, 2, At(0, 1, WallE)), Edited(walled, 2, At(1, 1, WallW)),
        Edited(walled, 2, At(0, 0, WallN)), Edited(walled, 2, At(0, 1, WallS)),
        Edited(walled, 2, At(1, 0, WallN)), Edited(walled, 2, At(1, 1, WallS)),
        Edited(walled, 3, At(1, 1, WallN)),
        Edited(walled, 2, At(0, 0, EveryBit & ~(Blocked | WallE | WallN)), At(1, 0, EveryBit & ~(Blocked | WallW | WallN)),
            At(0, 1, EveryBit & ~(Blocked | WallE | WallS)), At(1, 1, EveryBit & ~(Blocked | WallW | WallS))),
        Edited(walled, 1, At(0, 0, EveryBit & ~Blocked)),
        Sized(2, At(1, 1, Blocked)),
    ];

    private static uint[] OpenMap() => WithLimits(StandingScenes(false), 0, 0, 0);

    private static uint[] InnerWalls() => MapOracle.Patch([],
        [
            MapOracle.Region(0, 0, SceneFlags(StandingScenes(true))),
            MapOracle.Region(Least / RegionSize, Least / RegionSize, MapOracle.Flags(0, 0, 0, WallW)),
        ], LimitKeys());

    private static TileCommand EnteringWall(uint step, params uint[][] patches) => MapOracle.Case(step, CanStepOperation, 1,
        [Move(-1, 9, 0, E, 1), Move(0, 9, 0, W, 1), Move(-1, 8, 0, NE, 1), Move(-2, 8, 0, E, 2), Move(-1, 20, 0, E, 1)], patches);

    private static uint[] SeamMap(params uint[][] far) => MapOracle.Patch([],
        [MapOracle.Region(-1, 0), MapOracle.Region(0, 0, far)], [MapOracle.Key(-1, 0), MapOracle.Key(0, 0)]);

    /// <summary>The scenes at the origin and the four corner regions of the world, with an optional wall on plane 1 of one of those.</summary>
    private static uint[] WithLimits(Scene[] scenes, int wallX, int wallZ, uint wall)
    {
        uint[][] keys = LimitKeys();
        var regions = new uint[keys.Length][];
        regions[0] = MapOracle.Region(0, 0, SceneFlags(scenes));
        for (int i = 1; i < regions.Length; i++)
        {
            int x = LimitX(i), z = LimitZ(i);
            regions[i] = wall != 0 && x == wallX && z == wallZ
                ? MapOracle.Region(x / RegionSize, z / RegionSize, MapOracle.Flags(1, LimitTile(z), LimitTile(x), wall))
                : MapOracle.Region(x / RegionSize, z / RegionSize);
        }
        return MapOracle.Patch([], regions, keys);
    }

    private static uint[][] LimitKeys()
    {
        var keys = new uint[5][];
        keys[0] = MapOracle.Key(0, 0);
        for (int i = 1; i < keys.Length; i++) keys[i] = MapOracle.Key(LimitX(i) / RegionSize, LimitZ(i) / RegionSize);
        return keys;
    }

    private static int LimitX(int corner) => corner % 2 == 0 ? Most : Least;

    private static int LimitZ(int corner) => corner > 2 ? Most : Least;

    private static int LimitTile(int value) => value < 0 ? 0 : RegionSize - 1;

    private static int BorderTile(int delta) => delta < 0 ? 0 : delta > 0 ? RegionSize - 1 : FreeRow;

    private static int AnchorX(int scene) => scene % SceneRow * SceneSize + SceneAnchor;

    private static int AnchorZ(int scene) => scene / SceneRow * SceneSize + SceneAnchor;

    private static uint[][] SceneFlags(Scene[] scenes)
    {
        uint[][] flags = [];
        for (int i = 0; i < scenes.Length; i++)
            for (int j = 0; j < scenes[i].Flags.Length; j++)
            {
                uint[] flag = scenes[i].Flags[j];
                flags = Append(flags, MapOracle.Flags(0, AnchorZ(i) + (int)flag[1], AnchorX(i) + (int)flag[0], flag[2]));
            }
        return flags;
    }

    private static uint[][] Append(uint[][] rows, uint[] row)
    {
        var next = new uint[rows.Length + 1][];
        for (int i = 0; i < rows.Length; i++) next[i] = rows[i];
        next[rows.Length] = row;
        return next;
    }

    private static Scene Sized(int bodySize, params uint[][] flags) => new(bodySize, flags);

    private static Scene Edited(bool walled, int bodySize, params uint[][] flags) => new(bodySize, walled ? flags : []);

    private static uint[] At(int dx, int dz, uint bits) => [(uint)dx, (uint)dz, bits];

    private static uint[] InLane(bool alongX, int along, int lane, uint bits) => alongX ? At(along, lane, bits) : At(lane, along, bits);

    private static uint[] Body(int x, int z, int plane, int size) => [(uint)x, (uint)z, (uint)plane, (uint)size];

    private static uint[] Move(int x, int z, int plane, byte direction, int size) =>
        [(uint)x, (uint)z, (uint)plane, direction, (uint)size];
}
