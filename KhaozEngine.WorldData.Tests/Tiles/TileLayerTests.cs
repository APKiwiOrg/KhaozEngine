using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Who owns a layer's values and for how long. Runs alone, because the native counts cover the whole process.</summary>
// Everything that has to be collected is made in a method that is not inlined, so no frame of a test still holds it.
[Collection("AllocSensitive")]
public sealed class TileLayerTests
{
    private const int Count = TileRegion.TileCount;

    private static short[] Ramp(int length) => [.. Enumerable.Range(1, length).Select(i => (short)i)];

    private static (ulong Buffers, ulong Bytes, ulong Holders) Settle()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return TileLayerBuffer.UsageForTests();
    }

    [NativeFact]
    public void ABlockedReadKeepsTheOldValuesWhileItsLayerMovesOn()
    {
        var start = Settle();
        var layer = new TileLayer<short>(Ramp(Count));
        using ManualResetEventSlim held = new(), written = new();
        var reader = Task.Factory.StartNew(() => ReadLate(layer, held, written), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        held.Wait();

        // The write moves the layer, and the other share is gone. Only the read still holds the old buffer.
        HandOut(layer);
        layer[0] = -7;
        var usage = Settle();
        written.Set();
        Assert.Equal(Ramp(Count), reader.Result);
        Assert.Equal((start.Buffers + 2, start.Bytes + 2 * Count * sizeof(short)), (usage.Buffers, usage.Bytes));
        Assert.Equal(-7, layer[0]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HandOut(TileLayer<short> layer) => _ = layer.Share();

    // Optimized from its first call. A slower first version would keep every local alive to the end and hide a read that holds nothing.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static short[] ReadLate(TileLayer<short> layer, ManualResetEventSlim held, ManualResetEventSlim written)
    {
        using var read = layer.Read();
        var values = read.Values;
        held.Set();
        written.Wait();
        return values.ToArray();
    }

    [NativeFact]
    public void AVersionOutlivesTheDocumentAndEveryManagedLayer()
    {
        RegionCoord kept = new(0, 0), edited = new(1, 0);
        var start = Settle();
        using (var owner = TilePatchTests.Create(out var token))
        {
            Publish(token, kept, edited);
            using var held = TilePatchTests.Lease(token, out var lease);
            // The region that was sent with its bytes has one layer, the shared one has two.
            var usage = Settle();
            Assert.Equal((start.Buffers + 3, start.Bytes + (2 + 2 + 1) * Count, start.Holders + 3), usage);
            CheckPublished(lease.lease, edited);
        }
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckPublished(ulong lease, RegionCoord edited)
    {
        var plane = TilePatchTests.ReadRows(lease, edited).Region.Planes[0];
        Assert.Equal(Ramp(Count), plane.Heights);
        Assert.Equal(Enumerable.Repeat((byte)TileSettings.Indoors, Count), plane.Settings);
        Assert.Null(plane.Underlay);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void Publish(ulong token, RegionCoord kept, RegionCoord edited)
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        foreach (var key in (RegionCoord[])[kept, edited])
            document.GetOrCreateRegion(key).Planes[0].Heights = new(Ramp(Count));
        var image = TileLiveImage.Capture(document, null, TileReadScope.Full);
        var first = TilePatchWriter.Apply(token, image, TilePatchTests.Standalone(image), 0);

        var ground = document.GetRegion(edited)!.Planes[0];
        ground.SettingsOrAlloc().Fill((byte)TileSettings.Indoors);
        TileLayerBuffer heights = ground.Heights!.Lend(), settings = ground.Settings!.Lend();
        var shared = new khaoz_tiles_shared_plane { coverage = TileRegionRows.AllLayers, presence = 1 | 32 };
        shared.layers[0] = heights.Token;
        shared.layers[5] = settings.Token;
        TilePatchTests.SendRetainedAndShared(token, first.Info, image.Header, kept, edited, &shared);
        GC.KeepAlive(heights);
        GC.KeepAlive(settings);
        // Published values stay. The document writes into buffers of its own from here on.
        ground.Heights[0] = -1;
        ground.Settings[0] = 0;
    }

    [NativeFact]
    public unsafe void AWriteIntoASharedBufferLeavesItAsItWas()
    {
        var layer = new TileLayer<short>(Ramp(Count));
        var first = layer.Lend();
        var view = layer.Share();
        layer[3] = 90;
        Assert.Equal(Ramp(Count), new ReadOnlySpan<short>(first.Data, first.Length).ToArray());
        Assert.Equal(Ramp(Count), view);
        Assert.Equal([1, 2, 3, 90, 5], layer.Take(5));

        // The new buffer belongs to this layer alone, so a second write stays in it.
        layer[4] = 91;
        var second = layer.Lend();
        Assert.NotSame(first, second);
        Assert.Equal([1, 2, 3, 90, 91], new ReadOnlySpan<short>(second.Data, 5).ToArray());

        // Nobody takes a mark off. The view writes elsewhere too, although it is the last layer over that buffer.
        view[0] = 92;
        Assert.Equal(Ramp(Count), new ReadOnlySpan<short>(first.Data, first.Length).ToArray());
        Assert.NotSame(first, view.Lend());
        GC.KeepAlive(first);
        GC.KeepAlive(second);
    }

    [NativeTheory]
    [InlineData(Count, -1)]
    [InlineData(Count, Count)]
    [InlineData(Count, int.MinValue)]
    [InlineData(Count, int.MaxValue)]
    [InlineData(0, 0)]
    public void AnIndexOutsideThrowsBeforeAnythingIsCopied(int length, int index)
    {
        var layer = new TileLayer<ushort>(length);
        var lent = layer.Lend();
        var usage = Settle();
        Assert.Throws<IndexOutOfRangeException>(() => layer[index]);
        Assert.Throws<IndexOutOfRangeException>(() => layer[index] = 1);
        Assert.Equal(usage, TileLayerBuffer.UsageForTests());
        Assert.Same(lent, layer.Lend());
    }

    [NativeFact]
    public void EveryShareEndsOnceWithItsLayers()
    {
        var start = Settle();
        int refused = TileLayerBuffer.RefusedReleasesForTests;
        Assert.True(UseLayers() > start.Buffers);
        Assert.Equal(start, Settle());
        Assert.Equal(refused, TileLayerBuffer.RefusedReleasesForTests);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong UseLayers()
    {
        var document = TileProductFixture.Complete();
        var plane = document.GetRegion(default)!.Planes[0];
        var views = Enumerable.Range(0, 5).Select(_ => plane.Heights!.Share()).ToArray();
        plane.Heights![0] = 4;
        views[2][0] = 5;
        plane.OverlayShape = [];
        plane.Trim(0);
        _ = TileRegionFile.Parse(TileRegionFile.WriteCanonical(document.GetRegion(default)!), default, 2, "layers");
        return TileLayerBuffer.UsageForTests().Buffers;
    }

    [NativeTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(Count - 1)]
    [InlineData(Count + 1)]
    public void ALayerHoldsZerosOrACopyOfAnyLength(int length)
    {
        Check<short>(i => (short)-i);
        Check(i => (ushort)(ushort.MaxValue - i));
        Check(i => (byte)(i + 1));

        void Check<T>(Func<int, T> value) where T : unmanaged, IEquatable<T>
        {
            Assert.Equal(new T[length], new TileLayer<T>(length));
            T[] values = [.. Enumerable.Range(0, length).Select(value)], before = [.. values];
            var layer = new TileLayer<T>(values);
            Assert.Equal(length, layer.Length);
            values.AsSpan().Clear();
            Assert.Equal(before, layer);
            Assert.Equal(before, layer.ToArray());
            Assert.Equal(before, Enumerable.Range(0, length).Select(i => layer[i]));

            var room = new T[length + 1];
            room[^1] = value(7);
            layer.CopyTo(room);
            Assert.Equal([.. before, value(7)], room);
            if (length != 0) Assert.Throws<ArgumentException>(() => layer.CopyTo(new T[length - 1]));
        }
    }

    [NativeFact]
    public void OnlyTheElementsOfAPlaneMakeALayer()
    {
        Refuse<sbyte>();
        Refuse<char>();
        Refuse<int>();
        Refuse<float>();
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileLayer<short>(-1));

        static void Refuse<T>() where T : unmanaged, IEquatable<T>
        {
            Assert.Throws<NotSupportedException>(() => new TileLayer<T>(4));
            Assert.Throws<NotSupportedException>(() => new TileLayer<T>(new T[4]));
        }
    }

    [NativeFact]
    public void AnEnumeratorSeesWhatIsWrittenBetweenTwoSteps()
    {
        TileLayer<short> layer = [1, 2, 3];
        var view = layer.Share();
        int sum = 0;
        foreach (short value in layer)
        {
            if (value == 1) layer[2] = 30;
            sum += value;
        }
        Assert.Equal(1 + 2 + 30, sum);
        Assert.Equal(6, view.Sum(value => value));
    }

    [NativeFact]
    public void ASecondNameOfALayerWritesTheWorldAndNotItsSnapshot()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        string world = Path.Combine(files.Directory, "world");
        var document = new TileWorldDocument { Id = "names", PlaneCount = 3 };
        var region = document.GetOrCreateRegion(default);
        TileLayer<short> name = new(Ramp(Count)), zeros = new(Count);
        region.Planes[0].Heights = name;
        region.Planes[2].Heights = zeros;
        Assert.Same(name, region.Planes[0].Heights);
        var snapshot = new TileWorldDocument { PlaneCount = 3 };
        snapshot.GetOrCreateRegion(default).Planes[0].Heights = name.Share();
        TileWorldFile.Save(document, world);
        Assert.False(region.Dirty);

        name[1] = 777;
        Assert.False(region.Dirty);
        region.Dirty = true;
        TileWorldFile.Save(document, world);
        var loaded = TileWorldFile.Load(world);
        Assert.Equal((777, 777, 2), (document.CornerHeightCm(1, 0, 0), loaded.CornerHeightCm(1, 0, 0), snapshot.CornerHeightCm(1, 0, 0)));

        // Nothing authored is not the same as authored zeros. The first follows the ground, the second does not.
        Assert.Null(loaded.GetRegion(default)!.Planes[1].Heights);
        Assert.Equal(new short[Count], loaded.GetRegion(default)!.Planes[2].Heights);
        Assert.Equal((777 + 300, 0), (loaded.CornerHeightCm(1, 0, 1), loaded.CornerHeightCm(1, 0, 2)));
    }

    [NativeFact]
    public void ABakeAsksItsRuleAboutTheWorldAsTheRuleLeftIt()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.UnderlayOrAlloc().Fill((ushort)1);
        var before = plane.SettingsOrAlloc().Share();
        var map = TileCollisionBaker.Bake(document, TileWorldCatalogs.Greybox(), (x, z, at) =>
        {
            // Each open tile blocks the one after it, so every second tile is blocked.
            bool blocked = (document.GetSettings(x, z, at) & TileSettings.Blocked) != 0;
            if (!blocked && x + 1 < TileRegion.Size) document.SetSettings(x + 1, z, at, TileSettings.Blocked);
            return blocked;
        });
        for (int z = 0; z < TileRegion.Size; z++)
            for (int x = 0; x < TileRegion.Size; x++)
                Assert.Equal((x & 1) != 0 ? TileCollisionFlags.Blocked : TileCollisionFlags.None, map.Get(x, z, 0));
        Assert.Equal(new byte[Count], before);
        // Without a rule the bake reads the layers itself, and they hold what the rule wrote.
        Assert.Equal(map.Planes(default)![0], TileCollisionBaker.Bake(document, TileWorldCatalogs.Greybox()).Planes(default)![0]);
    }

    [NativeFact]
    public async Task WithoutTheLibraryTheFirstLayerIsRefusedAndTheWorldStaysAsItWas()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        string world = Path.Combine(files.Directory, "world");
        var document = new TileWorldDocument { Id = "layers", PlaneCount = 2 };
        document.GetOrCreateRegion(default);
        document.SetUnderlay(1, 1, 0, 3);
        TileWorldFile.Save(document, world);
        await NativeTestProcess.RunWithoutLibrary(typeof(TileLayerTests).Assembly, "tile-missing-library", world);
    }

    internal static void CheckWithoutLibrary(string world)
    {
        Assert.False(NativeLibrary.TryLoad("khaoz_native", typeof(TileWorldDocument).Assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out _));
        string empty = Path.Combine(AppContext.BaseDirectory, "empty-world");
        var document = new TileWorldDocument { Id = "empty", PlaneCount = 2 };
        document.AddObject("tree", document.GetOrCreateRegion(default).Coord.OriginX + 1, 2, 0, 1);
        document.SetMarker("spawn", 3, 3, 0);
        TileWorldFile.Save(document, empty);
        document = TileWorldFile.Load(empty);
        Assert.Equal((0, 300, 0), (document.CornerHeightCm(5, 5, 0), document.CornerHeightCm(5, 5, 1), document.GetUnderlay(5, 5, 0)));
        Assert.Equal("tree", Assert.Single(document.AllObjects()).ArchetypeId);

        var region = document.GetRegion(default)!;
        var streamed = TileWorldSource.Open(world);
        Action[] first =
        [
            () => _ = new TileLayer<short>(Count), () => _ = new TileLayer<byte>(0), () => _ = new TileLayer<ushort>(new ushort[3]),
            () => region.Planes[0].Settings = [1, 2, 3],
            () => document.SetUnderlay(1, 1, 0, 3), () => document.SetOverlay(1, 1, 1, 3),
            () => document.SetOverlayShape(1, 1, 0, TileOverlayShape.CornerQuarter), () => document.SetOverlayRotation(1, 1, 0, 2),
            () => document.SetSettings(1, 1, 0, TileSettings.Blocked), () => document.SetCornerHeightCm(1, 1, 0, 5),
            () => document.SetCornerHeightCm(1, 1, 1, 5), () => document.FillDerivedHeights(region, 1),
            () => TileWorldFile.Load(world), () => streamed.EnsureLoaded(default(RegionCoord)),
        ];
        foreach (var make in first)
        {
            var refusal = Assert.Throws<NativeLibraryUnavailableException>(make);
            Assert.Equal(NativeProbeStatus.LoadFailed, refusal.Reason);
            Assert.False(region.Dirty);
            Assert.All(region.Planes, plane => Assert.True(plane.IsEmpty));
        }
        Assert.Empty(streamed.Document.Regions);
        Assert.Equal((true, false), (streamed.IsKnown(default), streamed.IsLoaded(default)));

        // A creation that failed has nothing to end, and its finalizer must not end the process either.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.Equal(0, TileLayerBuffer.RefusedReleasesForTests);
    }
}
