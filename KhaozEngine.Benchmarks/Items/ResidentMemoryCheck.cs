using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace KhaozEngine.Benchmarks.Items;

/// <summary>How far one <see cref="ResidentMemoryCheck"/> step moved the reading, and how far it had to.</summary>
internal readonly record struct ResidentMemoryStep(string Name, long ExpectedBytes, long MeasuredBytes);

/// <summary>Checks <see cref="ResidentMemory.Read"/> against memory of a known size.</summary>
// The reading covers the whole process, so this runs in one that holds nothing else. In a test host the pools, threads
// and timers of earlier tests give memory back whenever they like.
internal static class ResidentMemoryCheck
{
    internal const string Prefix = "resident-memory-check: ";
    internal const string LiveSet = "live set";
    internal const string LargeObjectGaps = "large object gaps";
    internal const string ReturnedRegion = "returned region";
    internal const string NothingRetained = "nothing retained";

    internal const int BlockBytes = 1024 * 1024;
    const int BlockCount = 16;
    const long LiveBytes = (long)BlockBytes * BlockCount;

    internal static void Run(TextWriter output)
    {
        foreach (ResidentMemoryStep step in new[] { RetainLiveSet(), RetainInsideGaps(), RetainWhileARegionReturns(), RetainNothing() })
            output.WriteLine(Prefix + JsonSerializer.Serialize(step));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ResidentMemoryStep RetainLiveSet()
    {
        long before = ResidentMemory.Read();
        List<byte[]> held = RetainLargeBlocks();
        long after = ResidentMemory.Read();
        GC.KeepAlive(held);
        return new(LiveSet, LiveBytes, after - before);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ResidentMemoryStep RetainInsideGaps()
    {
        // The collector does not compact the large object heap, so the 16 blocks fit into the 48 MiB of gaps before the survivor.
        var survivor = new byte[1][];
        LeaveLargeObjectGaps(48, survivor);

        long before = ResidentMemory.Read();
        List<byte[]> held = RetainLargeBlocks();
        long after = ResidentMemory.Read();
        GC.KeepAlive(held);
        GC.KeepAlive(survivor);
        return new(LargeObjectGaps, LiveBytes, after - before);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ResidentMemoryStep RetainWhileARegionReturns()
    {
        // Without its survivor the region with 32 MiB of gaps goes back to the collector. The small pages never land in it.
        var survivor = new byte[1][];
        LeaveLargeObjectGaps(32, survivor);

        long before = ResidentMemory.Read();
        survivor[0] = null!;
        var pages = new byte[2_048][];
        for (int page = 0; page < pages.Length; page++) pages[page] = new byte[BlockBytes / 128];
        long after = ResidentMemory.Read();
        GC.KeepAlive(pages);
        return new(ReturnedRegion, LiveBytes - BlockBytes, after - before);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ResidentMemoryStep RetainNothing()
    {
        long before = ResidentMemory.Read();
        long after = ResidentMemory.Read();
        return new(NothingRetained, 0, after - before);
    }

    static List<byte[]> RetainLargeBlocks()
    {
        var held = new List<byte[]>(BlockCount);
        for (int i = 0; i < BlockCount; i++)
        {
            var block = new byte[BlockBytes];
            // Touch every page so the block cannot be an untouched reservation on any runtime.
            for (int b = 0; b < block.Length; b += 4096) block[b] = (byte)i;
            held.Add(block);
        }

        return held;
    }

    // Out of line and through the caller's array, so that no frame of the caller keeps a block alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void LeaveLargeObjectGaps(int deadBlocks, byte[][] survivor)
    {
        var blocks = new byte[deadBlocks + 1][];
        for (int i = 0; i < blocks.Length; i++) blocks[i] = new byte[BlockBytes];
        survivor[0] = blocks[deadBlocks];
    }
}
