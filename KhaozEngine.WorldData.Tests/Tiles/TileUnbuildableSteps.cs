using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Legal stand-ins for the broken content of the frozen steps, and the answers that only the engine is asked.</summary>
// The native trace replays short layers, empty object slots and regions with missing planes.
internal static class TileUnbuildableSteps
{
    private const ulong ShortLayer = (ulong)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, NoObject = (ulong)KHAOZ_TILES_OUTCOME_NULL_REFERENCE;
    private const ulong BadArgument = (ulong)KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE;

    /// <summary>The steps that ask nothing but the broken body.</summary>
    internal static bool Whole(uint step) => step is 7008 or 7009;

    /// <summary>The layer at the length of a region, padded with what an absent one reads as.</summary>
    internal static TileLayer<T>? Layer<T>(T[]? values) where T : unmanaged, IEquatable<T>
    {
        if (values is null) return null;
        Array.Resize(ref values, TileRegion.TileCount);
        return new(values);
    }

    /// <summary>An object with a key that no catalog has, so that the slots behind it keep their numbers.</summary>
    internal static TileObject EmptySlot(long id = 0) => new() { Id = id, ArchetypeId = "no such archetype" };

    // The ordinal of each failure that needs the broken world.
    private static int[] Skipped(uint step) => step switch
    {
        14109 => [0, 1, 2, 3, 4, 5],
        14111 => [6, 7],
        15009 => [1, 3, 9],
        15010 => [0, 1, 2, 3, 4, 5, 6, 7, 8, 13, 16, 17],
        15011 => [1, 2, 4],
        15101 => [5, 6],
        15204 => [7, 9, 13],
        15205 => [22, 23],
        15304 => [10],
        15305 => [6, 8, 10],
        16203 => [0, 1, 2, 3, 6],
        16209 => [1],
        16301 => [3, 5, 6, 7, 11],
        16304 => [5, 6, 8],
        18009 => [4, 5, 7],
        19005 => [1, 2, 3, 4],
        19102 => [1, 7, 8, 10, 13],
        19104 => [13],
        19105 => [0, 1, 3, 9, 11, 12, 13, 14],
        20004 => [28, 29, 31, 36, 37, 39],
        20105 => [3, 4, 6, 7, 12, 13, 14, 17, 19],
        20205 => [0, 2],
        21100 => [16, 17, 19, 20],
        21105 => [0, 1, 2, 3],
        22300 => [2, 3],
        22406 => [3, 4],
        22505 => [1],
        24018 => [8],
        _ => [],
    };

    /// <summary>All answers in order, with the frozen failure in place of each one that needs the broken world.</summary>
    internal static TileRow[] Rows(TileCommand command, IEnumerable<TileRow[]> answers, Func<TileRow, bool>? tail = null)
    {
        int[] skipped = Skipped(command.Step);
        if (skipped.Length == 0) return [.. answers.SelectMany(answer => answer)];
        TileRow[] frozen = TileOracleRunner.Evaluate(command);
        var rows = new List<TileRow>();
        var taken = new List<int>();
        int ordinal = 0;
        foreach (var answer in answers)
        {
            if (FailsOnBroken(command.Step, frozen, rows.Count) && !answer.Take(2).SequenceEqual(frozen.Skip(rows.Count).Take(2)))
            {
                taken.Add(ordinal);
                rows.AddRange(frozen.Skip(rows.Count).Take(2));
                while (tail is not null && rows.Count < frozen.Length && tail(frozen[rows.Count])) rows.Add(frozen[rows.Count]);
            }
            else rows.AddRange(answer);
            ordinal++;
        }
        Assert.Equal(skipped, taken);
        return [.. rows];
    }

    /// <summary>True when the step skips answers and the frozen answer of this world is one of them.</summary>
    internal static bool Skips(uint step, int ordinal, TileRow[] frozenAnswer) =>
        Array.IndexOf(Skipped(step), ordinal) >= 0 && FailsOnBroken(step, frozenAnswer, 0);

    private static bool HasPaddedPlanes(uint step) => step is 14111 or 15009 or 15010 or 15101 or 15204 or 15305 or 16203 or
        16304 or 18009 or 19005 or 19102 or 20004 or 20105 or 21100 or 21105 or 22406;

    private static bool FailsOnBroken(uint step, TileRow[] frozen, int at) => at + 1 < frozen.Length &&
        (frozen[at] is { Id: 900, Bits: ShortLayer or NoObject } ||
        (HasPaddedPlanes(step) && frozen[at] is { Id: 900, Bits: BadArgument } && frozen[at + 1].Text is "p" or "plane"));
}
