using System;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileMapParityTests;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Publishes a native copy of a live collision map, for the calls that ask a copy.</summary>
internal static class TileMapReads
{
    /// <summary>A copy of the map as it is now, which ends with the read.</summary>
    internal static TileMapRead Read(TileCollisionMap map)
    {
        using var owner = TileVersionReads.Create(out ulong writer);
        var info = Send(writer, Stored(map), [], default);
        var lease = new TileSharedLease(TileVersionReads.Lease(writer, out _));
        Assert.True(lease.TryBorrow(out var borrow));
        lease.Retire();
        return new(TileNativeWriter.ContextOf(info), borrow);
    }

    /// <summary>The stored flags themselves, also of a key whose tiles no world coordinate reaches.</summary>
    internal static MapRows Stored(TileCollisionMap map)
    {
        RegionCoord[] regions = [.. map.Regions];
        int stride = map.PlaneCount * TileRegion.TileCount;
        var flags = new ushort[regions.Length * stride];
        for (int i = 0; i < regions.Length; i++)
        {
            using var held = new TileCollisionFlagsView(map.Block(regions[i]));
            held.Values.CopyTo(flags.AsSpan(i * stride, stride));
        }
        return new(map.PlaneCount, regions, flags);
    }

    internal static void Refused<T>(in TileMapRead read, Action<TileMapRead> attempt) where T : Exception
    {
        try
        {
            attempt(read);
        }
        catch (T error) when (error.GetType() == typeof(T))
        {
            return;
        }
        throw new Xunit.Sdk.XunitException($"Expected {typeof(T).Name}.");
    }
}
