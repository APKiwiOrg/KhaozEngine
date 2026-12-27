using System;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileLayerTests;

namespace KhaozEngine.Tests.WorldData;

/// <summary>How much native memory a world holds while it is used, and that nothing stays when it is gone. Runs alone, because the native counts cover the whole process.</summary>
// Each world lives and ends in methods that are not inlined, so no frame of a test still holds a part of it.
[Collection("AllocSensitive")]
public sealed class TileLayerMemoryTests
{
    private const int Count = TileRegion.TileCount;

    private static void AssertGrown((ulong Buffers, ulong Bytes, ulong Holders) start, int buffers, int bytes)
    {
        var usage = Settle();
        Assert.Equal((buffers, bytes), ((int)(usage.Buffers - start.Buffers), (int)(usage.Bytes - start.Bytes)));
    }

    [NativeFact]
    public void ASparseWorldHoldsTheLayersItHasAndNoMore()
    {
        var start = Settle();
        UseSparseWorld(start);
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseSparseWorld((ulong, ulong, ulong) start)
    {
        // Forty regions with four planes each, and three layers in all of them.
        var document = new TileWorldDocument { PlaneCount = 4 };
        for (int i = 0; i < 40; i++) document.GetOrCreateRegion(new(i % 8, i / 8));
        document.SetCornerHeightCm(1, 1, 0, 5);
        document.SetSettings(TileRegion.Size + 1, 1, 3, TileSettings.Indoors);
        document.SetUnderlay(2 * TileRegion.Size + 1, 1, 1, 7);
        AssertGrown(start, 3, (2 + 1 + 2) * Count);

        // A published copy adds none, and a region that goes takes its own along.
        using var mirror = document.StartNativeMirror();
        Publish(document, null);
        AssertGrown(start, 3, (2 + 1 + 2) * Count);
        Assert.True(document.DeleteRegion(new(2, 0)));
        Publish(document, null);
        AssertGrown(start, 2, (2 + 1) * Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Publish(TileWorldDocument document, TileWorldCatalogs? catalogs) => TileProductFixture.Read(document, catalogs).Dispose();

    [NativeFact]
    public void EachSnapshotOfAWrittenRegionHoldsItsOwnValuesUntilItGoes()
    {
        var start = Settle();
        TakeSnapshots(start);
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TakeSnapshots((ulong, ulong, ulong) start)
    {
        const int snapshots = 8;
        var document = new TileWorldDocument { PlaneCount = 1 };
        document.GetOrCreateRegion(default);
        document.SetCornerHeightCm(0, 0, 0, -1);
        document.SetUnderlay(0, 0, 0, 7);
        var held = new TileWorldDocument?[snapshots];
        for (int i = 0; i < snapshots; i++) TakeAndWrite(document, held, i);

        // One height layer for each snapshot and the document's own. Nobody wrote the underlay, so all of them share one.
        AssertGrown(start, snapshots + 2, (snapshots + 2) * 2 * Count);
        int buffers = snapshots + 2;
        foreach (int gone in (int[])[5, 0, 7, 2, 1, 6, 4, 3])
        {
            held[gone] = null;
            buffers--;
            AssertGrown(start, buffers, buffers * 2 * Count);
            for (int i = 0; i < snapshots; i++) CheckSnapshot(held[i], i);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TakeAndWrite(TileWorldDocument document, TileWorldDocument?[] held, int at)
    {
        var snapshot = new TileWorldDocument { PlaneCount = 1 };
        TilePlaneData from = document.GetRegion(default)!.Planes[0], to = snapshot.GetOrCreateRegion(default).Planes[0];
        to.Heights = from.Heights!.Copy();
        to.Underlay = from.Underlay!.Copy();
        held[at] = snapshot;
        document.SetCornerHeightCm(0, 0, 0, (short)at);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckSnapshot(TileWorldDocument? snapshot, int at)
    {
        if (snapshot is not null) Assert.Equal((at - 1, 7), (snapshot.CornerHeightCm(0, 0, 0), snapshot.GetUnderlay(0, 0, 0)));
    }

    [NativeFact]
    public void ALeaseFromTheStartKeepsOnlyTheLayersThatWereWrittenSince()
    {
        var start = Settle();
        EditBesideALease(start);
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void EditBesideALease((ulong Buffers, ulong Bytes, ulong Holders) start)
    {
        var document = TileProductFixture.Complete();
        var catalogs = TileProductFixture.Catalogs();
        using var mirror = document.StartNativeMirror();
        Assert.True(mirror.TryAcquireRendererLease(catalogs, out var lease, out _));
        using var held = lease;
        var loaded = Settle();
        // The patch makes the rows of a region anew with each change: one object with a name of three letters.
        const int rowBytes = 40 + 3 * sizeof(char);
        // A hundred edits, each with a publication, that go around three layers of two regions.
        for (int i = 1; i <= 100; i++)
        {
            Edit(document, i);
            Publish(document, catalogs);
            if (i % 20 == 0) AssertGrown(loaded, 3 + 2, (2 + 2 + 1) * Count + 2 * rowBytes);
        }
        CheckFirstVersion(lease!.Token);
        Assert.True(start.Buffers < loaded.Buffers);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Edit(TileWorldDocument document, int number)
    {
        switch (number % 3)
        {
            case 0: document.SetCornerHeightCm(3, 3, 0, (short)number); break;
            case 1: document.SetUnderlay(3, 3, 0, (ushort)number); break;
            default: document.SetSettings(3 - TileRegion.Size, 3, 0, (TileSettings)(number & 31)); break;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckFirstVersion(ulong lease)
    {
        int at = TilePlaneData.Index(3, 3);
        TilePlaneData ground = TileVersionReads.ReadRows(lease, default).Region.Planes[0], west = TileVersionReads.ReadRows(lease, new(-1, 0)).Region.Planes[0];
        Assert.Equal((25, 9, 0), (ground.Heights![at], ground.Underlay![at], west.Settings![at]));
    }
}
