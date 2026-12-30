using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.TileWorld;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileRegionMaterializerTests(ITestOutputHelper output)
{
    [NativeFact]
    public void SharedRowsMatchTheCurrentReaderAndReuseExactTextAcrossTagsAndNames()
    {
        var original = MakeRegion();
        byte[] rows = TileRegionRows.Stage(original).Encode();
        var expected = TileRegionRows.Decode(rows).Region;
        using var shares = Shares(original);
        var adopted = TileFileMaterializer.TakeRegion(shares, original.Coord, original.Planes.Length);

        Assert.Equal(TileRegionRows.Stage(expected).Encode(), TileRegionRows.Stage(adopted).Encode());
        Assert.Same(adopted.Objects[0].ArchetypeId, adopted.Objects[0].Tags![1]);
        Assert.Same(adopted.Objects[0].Tags![1], adopted.Markers[0].Name);
        Assert.Same(adopted.Objects[0].Tags![3], adopted.Markers[0].Tags![0]);
        adopted.Markers[0].Tags![0] = "changed";
        Assert.Equal("\ud800", adopted.Objects[0].Tags![3]);
    }

    [NativeFact]
    public unsafe void FirstAskKeepsTheSharesAndAnObjectWriteRepacksOnlyItsRegion()
    {
        var original = MakeRegion();
        using var shares = Shares(original);
        var layerTokens = shares.Layers.ToArray().Select(block => block.Token).ToArray();
        ulong objects = shares.Region.Objects.Token;
        ulong markers = shares.Region.Markers.Token;
        var adopted = TileFileMaterializer.TakeRegion(shares, original.Coord, original.Planes.Length);
        var other = MakeRegion(new RegionCoord(0, 0));
        using var otherShares = Shares(other);
        ulong otherObjects = otherShares.Region.Objects.Token;
        var neighbor = TileFileMaterializer.TakeRegion(otherShares, other.Coord, other.Planes.Length);
        var doc = new TileWorldDocument { PlaneCount = original.Planes.Length };
        doc.AttachRegion(adopted);
        doc.AttachRegion(neighbor);
        Assert.Equal(0UL, adopted.EditedAt);

        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = world.Ask();
            var layerBlocks = new TileNativeBlock?[layerTokens.Length];
            adopted.Plane(0).MarkLayers(layerBlocks.AsSpan(0, TilePlaneData.LayerCount));
            adopted.Plane(1).MarkLayers(layerBlocks.AsSpan(TilePlaneData.LayerCount));
            Assert.Equal(layerTokens, layerBlocks.Select(block => block?.Token ?? 0));
            Assert.Equal(objects, adopted.ObjectRows.Token);
            Assert.Equal(markers, adopted.MarkerRows.Token);

            adopted.Objects[0].X++;
            var next = world.Ask();
            Assert.NotSame(first, next);
            Assert.True(adopted.EditedAt > first.At);
            Assert.Equal(0UL, neighbor.EditedAt);
            Assert.NotEqual(objects, adopted.ObjectRows.Token);
            Assert.Equal(markers, adopted.MarkerRows.Token);
            Assert.Equal(otherObjects, neighbor.ObjectRows.Token);
            using var held = next.Hold();
            Assert.Equal(adopted.Objects[0].X, held.CopyRegion(adopted.Coord).Objects[0].X);

            var heights = adopted.Plane(0).Heights!;
            short initialHeight = heights[0];
            heights[0]++;
            Assert.NotEqual(layerTokens[0], heights.Lend().Token);
            Assert.Equal(initialHeight, *(short*)layerBlocks[0]!.Data);
            GC.KeepAlive(layerBlocks);
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RefusedAdoptionReleasesEveryShareAndTheNextTryCanAttach(int preceding)
    {
        var original = MakeRegion();
        var doc = new TileWorldDocument { PlaneCount = original.Planes.Length };
        var writer = new TileRowWriter();
        original.ObjectRows.Lend(writer);
        original.MarkerRows.Lend(writer);
        var before = TileLayerTests.Settle();
        int refused = TileNativeBlock.RefusedReleasesForTests;

        using (var shares = Shares(original))
        {
            // With all eight shares taken over, only a marker block of the wrong kind can still fail.
            bool late = preceding == 8;
            if (late) shares.Region.Markers.Kind = shares.Region.Objects.Kind;
            else TileNativeBlock.FailCreationAfterForTests(preceding);
            try { Assert.IsType(late ? typeof(InvalidDataException) : typeof(OutOfMemoryException), Record.Exception(() => Attach(shares))); }
            finally { TileNativeBlock.FailNextCreationForTests(false); }
            // Before anything is collected, so that no finalizer does the release for it.
            Assert.Equal(before, TileNativeBlock.UsageForTests());
        }

        Assert.Empty(doc.Regions);
        Assert.Equal(before, TileLayerTests.Settle());
        Assert.Equal(refused, TileNativeBlock.RefusedReleasesForTests);
        using var retry = Shares(original);
        Attach(retry);
        Assert.Equal(original.Coord, Assert.Single(doc.Regions).Key);
        GC.KeepAlive(original);

        void Attach(TileRegionShares shares) =>
            doc.AttachRegion(TileFileMaterializer.TakeRegion(shares, original.Coord, original.Planes.Length));
    }

    [NativeFact]
    public void AnOwnerThatNobodyDisposesLosesNoShare()
    {
        var original = MakeRegion();
        var writer = new TileRowWriter();
        original.ObjectRows.Lend(writer);
        original.MarkerRows.Lend(writer);
        var before = TileLayerTests.Settle();
        int refused = TileNativeBlock.RefusedReleasesForTests;

        var heights = TakeHeightsAndForgetTheOwner(original);
        var after = TileLayerTests.Settle();
        Assert.Equal((before.Buffers + 1, before.Holders + 1), (after.Buffers, after.Holders));
        Assert.Equal(-321, heights[0]);
        Assert.Equal(refused, TileNativeBlock.RefusedReleasesForTests);
        GC.KeepAlive(original);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TileLayer<short> TakeHeightsAndForgetTheOwner(TileRegion region) =>
        TileLayer<short>.FromShared(Shares(region).TakeLayer(0, 0)!);

    [NativeFact]
    [Trait("Category", "Diagnostic")]
    public void CompareLargestRegionFixtureOnce()
    {
        var input = TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
            .Where(command => command.Opcode == Tiles.Oracle.TileOpcode.Region)
            .MaxBy(command => command.Payload.Length);
        int start = 4 + (int)input.Word(0);
        var bytes = input.Payload[start..];
        var coord = new RegionCoord(-1, 0);
        var original = TileRegionFileOracle.Parse(bytes, coord, 3, "fixture");
        using var shares = Shares(original);
        using var warmShares = Shares(MakeRegion());
        _ = TileFileMaterializer.TakeRegion(warmShares, new(-1, -2), 2);

        long started = Stopwatch.GetTimestamp();
        var old = TileRegionFileOracle.Parse(bytes, coord, 3, "fixture");
        var oldTime = Stopwatch.GetElapsedTime(started);
        started = Stopwatch.GetTimestamp();
        var shared = TileFileMaterializer.TakeRegion(shares, coord, 3);
        var sharedTime = Stopwatch.GetElapsedTime(started);

        Assert.Equal(TileRegionRows.Stage(old).Encode(), TileRegionRows.Stage(shared).Encode());
        output.WriteLine($"Region fixture {input.Step}, {bytes.Length} bytes: C# file parse {oldTime.TotalMicroseconds:F1} us, shared block materialization {sharedTime.TotalMicroseconds:F1} us.");
    }

    private static TileRegion MakeRegion(RegionCoord? regionCoord = null)
    {
        RegionCoord coord = regionCoord ?? new(-1, -2);
        var region = new TileRegion(coord, 2);
        var ground = region.Plane(0);
        ground.HeightsOrAlloc()[0] = -321;
        ground.UnderlayOrAlloc()[^1] = 32768;
        ground.OverlayOrAlloc()[21] = 65535;
        ground.OverlayShapeOrAlloc()[3] = 4;
        ground.OverlayRotationOrAlloc()[4] = 3;
        ground.SettingsOrAlloc()[6] = 129;
        int x = coord.OriginX, z = coord.OriginZ;
        region.Objects.AddRange([
            new() { Id = long.MaxValue, X = x + 8, Z = z + 9, Plane = 1, Rotation = -9, ArchetypeId = "鏡", Tags = [null!, "鏡", "", "\ud800"] },
            new() { Id = long.MaxValue, X = x + 2, Z = z + 3, ArchetypeId = "", Tags = [] },
            new() { Id = -1, X = x + 4, Z = z + 5, ArchetypeId = null! },
        ]);
        region.Markers.AddRange([
            new() { Name = "鏡", X = x + 6, Z = z + 7, Plane = 1, Tags = ["\ud800", "鏡"] },
            new() { Name = "", X = x + 2, Z = z + 3, Tags = [] },
            new() { Name = null!, X = x + 8, Z = z + 9 },
        ]);
        return region;
    }

    private static TileRegionShares Shares(TileRegion region)
    {
        var shares = new TileRegionShares(region.Planes.Length);
        try
        {
            shares.Region.PlaneCount = (uint)region.Planes.Length;
            var layers = new TileNativeBlock?[TilePlaneData.LayerCount];
            for (int i = 0; i < region.Planes.Length; i++)
            {
                region.Planes[i].MarkLayers(layers);
                for (int j = 0; j < layers.Length; j++)
                    shares.Layers[i * layers.Length + j] = IndependentShare(layers[j]);
            }
            var writer = new TileRowWriter();
            shares.Region.Objects = IndependentShare(region.ObjectRows.Lend(writer));
            shares.Region.Markers = IndependentShare(region.MarkerRows.Lend(writer));
            return shares;
        }
        catch
        {
            shares.Dispose();
            throw;
        }
    }

    private static unsafe TileSharedBlock IndependentShare(TileNativeBlock? block)
    {
        if (block is null) return default;
        ulong token;
        void* address;
        var text = block.TextUnits == 0 ? null :
            (ushort*)((byte*)block.Data + (long)block.Slots * TileNativeBlock.SlotSize(block.Kind));
        TileNativeRefusal.ThrowIfFailed(khaoz_tiles_block_create((uint)block.Kind, (uint)block.Slots,
            block.Data, text, (uint)block.TextUnits, &token, &address), default);
        GC.KeepAlive(block);
        return new()
        {
            Token = token, Address = (nint)address, Kind = (uint)block.Kind, Slots = (uint)block.Slots,
            TextUnits = (uint)block.TextUnits,
        };
    }
}
