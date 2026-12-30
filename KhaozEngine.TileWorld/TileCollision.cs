using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_move_kind;

namespace KhaozEngine.TileWorld;

/// <summary>The one movement primitive the tick movement and the pathfinder share.</summary>
public static class TileCollision
{
    /// <summary>Whether the whole tile is impassable, which needs no edge test.</summary>
    public static bool IsBlocked(TileCollisionMap map, int x, int z, int plane)
    {
        ArgumentNullException.ThrowIfNull(map);
        return (map.Get(x, z, plane) & TileCollisionFlags.Blocked) != 0;
    }

    /// <summary>Whether an agent anchored at (x, z) with an NxN footprint may STAND there: no footprint tile is Blocked
    /// (a region the map does not hold reads Blocked, so an unloaded tile refuses too) and no wall lies on an edge
    /// between two tiles of the footprint, so a body never stands across a fence. Each internal edge is read from
    /// BOTH of its tiles, the way <see cref="CanStep"/> reads the edge it crosses, so a wall set on one side only
    /// still refuses. For a one tile agent this is exactly <see cref="IsBlocked"/> negated.</summary>
    public static bool CanStand(TileCollisionMap map, int x, int z, int plane, int agentSize = 1)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        return map.Live.CanMove(new(x, z, plane), agentSize, (byte)KHAOZ_TILES_MOVE_STAND, default);
    }

    /// <summary>Whether an agent anchored at (x, z) with an NxN footprint may take one step in <paramref name="dir"/>.
    /// Cardinal: no wall on the leaving edge, target not blocked, no wall on the entering edge. Diagonal: the
    /// target is not blocked, neither corner bit forbids it, and all four cardinal sub-steps around the
    /// diagonal are legal (no corner cutting). NxN: every footprint tile must be able to take the step, and the
    /// destination must satisfy <see cref="CanStand"/>.</summary>
    public static bool CanStep(TileCollisionMap map, int x, int z, int plane, TileDirection dir, int agentSize = 1)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (agentSize < 1) throw new ArgumentOutOfRangeException(nameof(agentSize));
        _ = TileDirections.Delta(dir); // refuses a value that names no direction
        return map.Live.CanMove(new(x, z, plane), agentSize, (byte)KHAOZ_TILES_MOVE_STEP, dir);
    }

    /// <summary>The four cardinal steps of a one tile body from a tile, asked in one native call.</summary>
    internal static (bool N, bool E, bool S, bool W) CardinalSteps(TileCollisionMap map, int x, int z, int plane)
    {
        ArgumentNullException.ThrowIfNull(map);
        Span<khaoz_tiles_move_question> questions = stackalloc khaoz_tiles_move_question[4];
        Span<byte> answers = stackalloc byte[4];
        ReadOnlySpan<TileDirection> directions = [TileDirection.N, TileDirection.E, TileDirection.S, TileDirection.W];
        for (int i = 0; i < questions.Length; i++)
            questions[i] = new()
            {
                tile = TileMapRead.Coord(new(x, z, plane)), size = 1, kind = (byte)KHAOZ_TILES_MOVE_STEP,
                direction = (byte)directions[i],
            };
        map.Live.CanMove(questions, answers);
        return (answers[0] != 0, answers[1] != 0, answers[2] != 0, answers[3] != 0);
    }
}
