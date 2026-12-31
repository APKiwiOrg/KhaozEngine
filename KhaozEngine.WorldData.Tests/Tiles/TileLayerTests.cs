using System;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.TileWorld;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[CollectionDefinition("AllocSensitive", DisableParallelization = true)]
public sealed class AllocSensitiveCollection;

/// <summary>Who owns a layer's values and for how long. Runs alone, because the native counts cover the whole process.</summary>
// Everything that has to be collected is made in a method that is not inlined, so no frame of a test still holds it.
[Collection("AllocSensitive")]
public sealed class TileLayerTests
{
    private const int Count = TileRegion.TileCount;

    private static short[] Ramp(int length) => [.. Enumerable.Range(1, length).Select(i => (short)i)];

    /// <summary>The native layers once everything that nobody holds is gone.</summary>
    internal static (ulong Buffers, ulong Bytes, ulong Holders) Settle()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return TileNativeBlock.UsageForTests();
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
    private static void HandOut(TileLayer<short> layer) => _ = layer.Copy();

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
        // Only the number of a native lease is left, and nothing managed knows it.
        ulong lease = PublishAndLease(kept, edited);
        // The untouched region has one layer and the edited region has two.
        var usage = Settle();
        Assert.Equal((start.Buffers + 3, start.Bytes + (2 + 2 + 1) * Count, start.Holders + 3), usage);
        CheckPublished(lease, edited);
        Assert.Equal((int)khaoz_status_code.KHAOZ_OK, KhaozNative.khaoz_worldstore_release_lease(lease));
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe ulong PublishAndLease(RegionCoord kept, RegionCoord edited)
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        foreach (var key in (RegionCoord[])[kept, edited])
            document.GetOrCreateRegion(key).Planes[0].Heights = new(Ramp(Count));
        var owner = TileNativeWorld.Of(document);
        try
        {
            owner.Publish();
            var ground = document.GetRegion(edited)!.Planes[0];
            ground.SettingsOrAlloc().Fill((byte)TileSettings.Indoors);
            owner.Publish();
            khaoz_worldstore_lease_info lease;
            Assert.Equal((int)khaoz_status_code.KHAOZ_OK, KhaozNative.khaoz_worldstore_lease_current(owner.WriterForTests, &lease));
            ground.Heights![0] = -1;
            ground.Settings![0] = 0;
            return lease.lease;
        }
        finally { owner.End(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckPublished(ulong lease, RegionCoord edited)
    {
        var plane = TileVersionReads.ReadRows(lease, edited).Region.Planes[0];
        Assert.Equal(Ramp(Count), plane.Heights);
        Assert.Equal(Enumerable.Repeat((byte)TileSettings.Indoors, Count), plane.Settings);
        Assert.Null(plane.Underlay);
    }

    [NativeFact]
    public unsafe void AWriteIntoASharedBufferLeavesItAsItWas()
    {
        var layer = new TileLayer<short>(Ramp(Count));
        var first = layer.Lend();
        var view = layer.Copy();
        layer[3] = 90;
        Assert.Equal(Ramp(Count), new ReadOnlySpan<short>(first.Data, first.Slots).ToArray());
        Assert.Equal(Ramp(Count), view);
        Assert.Equal([1, 2, 3, 90, 5], layer.Take(5));

        // The new buffer belongs to this layer alone, so a second write stays in it.
        layer[4] = 91;
        var second = layer.Lend();
        Assert.NotSame(first, second);
        Assert.Equal([1, 2, 3, 90, 91], new ReadOnlySpan<short>(second.Data, 5).ToArray());

        // Nobody takes a mark off. The view writes elsewhere too, although it is the last layer over that buffer.
        view[0] = 92;
        Assert.Equal(Ramp(Count), new ReadOnlySpan<short>(first.Data, first.Slots).ToArray());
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
        Assert.Equal(usage, TileNativeBlock.UsageForTests());
        Assert.Same(lent, layer.Lend());
    }

    private static TileLayer<short>? _handedBack;

    private sealed class HandsItsLayerBack(TileLayer<short> layer)
    {
        ~HandsItsLayerBack() => _handedBack = layer;
    }

    [NativeFact]
    public void ALayerThatAFinalizerHandsBackKeepsItsValuesUntilItIsReallyGone()
    {
        var start = Settle();
        LeaveNew();
        Assert.Equal(start.Holders + 1, Settle().Holders);
        // The second time the layer has been through a finalizer already.
        LeaveAgain();
        Assert.Equal(start.Holders + 1, Settle().Holders);
        CheckAndDrop();
        Assert.Equal(start, Settle());

        // Methods of their own, so no register of this one still names the layer.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Leave(TileLayer<short> layer) => _ = new HandsItsLayerBack(layer);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void LeaveNew() => Leave([1, 2, 3]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void LeaveAgain()
        {
            Leave(_handedBack!);
            _handedBack = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CheckAndDrop()
        {
            Assert.Equal([1, 2, 3], _handedBack!);
            _handedBack = null;
        }
    }

    [NativeFact]
    public void EveryShareEndsOnceWithItsLayers()
    {
        var start = Settle();
        int refused = TileNativeBlock.RefusedReleasesForTests;
        Assert.True(UseLayers() > start.Buffers);
        Assert.Equal(start, Settle());
        Assert.Equal(refused, TileNativeBlock.RefusedReleasesForTests);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong UseLayers()
    {
        var document = TileProductFixture.Complete();
        var plane = document.GetRegion(default)!.Planes[0];
        var views = Enumerable.Range(0, 5).Select(_ => plane.Heights!.Copy()).ToArray();
        plane.Heights![0] = 4;
        views[2][0] = 5;
        _ = new TileLayer<byte>(0);
        plane.OverlayShape = new(Count);
        plane.Trim(0);
        _ = TileRegionFileOracle.Parse(TileRegionFile.PreviewCanonical(document.GetRegion(default)!), default, 2, "layers");
        return TileNativeBlock.UsageForTests().Buffers;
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
        var view = layer.Copy();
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
    public async Task AnIndexedReaderSeesOneValueDuringWritesAndHandouts()
    {
        const int rounds = 16;
        // Both bytes differ, so half of a write would show.
        short[] values = [0x12AB, 0x34CD];
        TileLayer<short> layer = [values[0]];
        using var barrier = new Barrier(2);
        using var stop = new CancellationTokenSource();
        var reader = Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            for (int i = 0; i < rounds; i++)
            {
                barrier.SignalAndWait(stop.Token);
                // Every second write goes into a new block, the others into the one in place.
                if (i % 2 == 0) _ = layer.Lend();
                layer[0] = values[(i + 1) % 2];
                barrier.SignalAndWait(stop.Token);
            }
        }
        catch
        {
            stop.Cancel();
            await reader;
            throw;
        }
        Assert.True(await reader);

        bool Read()
        {
            try
            {
                bool valid = true;
                for (int i = 0; i < rounds; i++)
                {
                    barrier.SignalAndWait(stop.Token);
                    for (int read = 0; read < rounds; read++)
                        valid &= values.Contains(layer[0]);
                    barrier.SignalAndWait(stop.Token);
                    valid &= layer[0] == values[(i + 1) % 2];
                }
                return valid;
            }
            catch
            {
                stop.Cancel();
                throw;
            }
        }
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
        snapshot.GetOrCreateRegion(default).Planes[0].Heights = name.Copy();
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
    public void EachLoadedLayerRegistersItsFirstEditBeforeAnyHandout()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        string world = Path.Combine(files.Directory, "world");
        var document = new TileWorldDocument { Id = "loaded", PlaneCount = 2 };
        document.GetOrCreateRegion(default);
        document.SetCornerHeightCm(0, 0, 1, 3);
        document.SetUnderlay(0, 0, 1, 3);
        document.SetOverlay(0, 0, 1, 3);
        document.SetOverlayShape(0, 0, 1, TileOverlayShape.DiagonalHalf);
        document.SetOverlayRotation(0, 0, 1, 3);
        document.SetSettings(0, 0, 1, TileSettings.Indoors);
        TileWorldFile.Save(document, world);

        var source = TileWorldSource.Open(world);
        var region = source.EnsureLoaded(default(RegionCoord))!;
        var plane = region.Plane(1);
        Assert.Equal((region.JoinedAt, 0UL), (region.ChangedAt, region.EditedAt));

        Edit(plane.Heights!, (short)6);
        Edit(plane.Underlay!, (ushort)6);
        Edit(plane.Overlay!, (ushort)6);
        Edit(plane.OverlayShape!, (byte)TileOverlayShape.CornerQuarter);
        Edit(plane.OverlayRotation!, (byte)0);
        Edit(plane.Settings!, (byte)TileSettings.Blocked);
        Assert.False(region.Dirty);

        void Edit<T>(TileLayer<T> layer, T value) where T : unmanaged, IEquatable<T>
        {
            ulong expected = source.Document.Now + 1;
            layer[0] = value;
            Assert.Equal(value, layer[0]);
            Assert.Equal((expected, expected, expected), (source.Document.Now, region.ChangedAt, region.EditedAt));
        }
    }

    [NativeFact]
    public void ABakeAsksItsRuleAboutTheWorldAsTheRuleLeftIt()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.UnderlayOrAlloc().Fill((ushort)1);
        var before = plane.SettingsOrAlloc().Copy();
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
        var normal = TileCollisionBaker.Bake(document, TileWorldCatalogs.Greybox());
        using var customFlags = new TileCollisionFlagsView(map.Block(default));
        using var normalFlags = new TileCollisionFlagsView(normal.Block(default));
        Assert.Equal(customFlags.Values.ToArray(), normalFlags.Values.ToArray());
    }

    /// <summary>Adds up the native memory that the runtime is told about.</summary>
    private sealed class ChargeListener : EventListener
    {
        private readonly ManualResetEventSlim _ended = new();
        private long _added, _removed;

        protected override void OnEventSourceCreated(EventSource source)
        {
            const EventKeywords gc = (EventKeywords)1;
            if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, gc);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            bool added = e.EventName == "IncreaseMemoryPressure";
            if (!added && e.EventName != "DecreaseMemoryPressure") return;
            long charge = Convert.ToInt64(e.Payload![0], CultureInfo.InvariantCulture);
            if (charge != 1) Interlocked.Add(ref (added ? ref _added : ref _removed), charge);
            else if (!added) _ended.Set();
        }

        /// <summary>The sums once every event before this call has come in.</summary>
        internal (long Added, long Removed) Finish()
        {
            GC.AddMemoryPressure(1);
            GC.RemoveMemoryPressure(1);
            Assert.True(_ended.Wait(TimeSpan.FromMinutes(1)), "The runtime reported no memory pressure.");
            return (Volatile.Read(ref _added), Volatile.Read(ref _removed));
        }
    }

    // A length that no other layer of this process has.
    private const int Odd = 3001;

    [NativeFact]
    public void EachBufferIsChargedOnceAndGivenBackOnce()
    {
        Settle();
        long before = TileNativePressure.Process.Held;
        Assert.Equal(before + 5 * 2 * Odd, HeldWithFiveBuffers());
        Settle();
        Assert.Equal(before, TileNativePressure.Process.Held);
    }

    [NativeFact]
    public void RowPressureIncludesTheTextsAndIsReturnedWithTheBlock()
    {
        Settle();
        const int textUnits = 2873;
        long before = TileNativePressure.Process.Held;
        Assert.Equal(before + 40 + 2 * textUnits, HeldWithARowBlock(textUnits));
        Settle();
        Assert.Equal(before, TileNativePressure.Process.Held);
    }

    [NativeTheory]
    [InlineData(1)]
    [InlineData(3000)]
    public void TheRuntimeHearsOfBuffersAndOfTheirEnd(int count)
    {
        const long slack = TileNativePressure.Slack;
        Settle();
        using var charges = new ChargeListener();
        ChargeBuffers(count, 3 * (int)slack / count);
        Settle();
        var (added, removed) = charges.Finish();
        // It may already have been told one slack more than there was, and may still be told one more than there is.
        Assert.InRange(added, 2 * slack - count, 3 * slack);
        Assert.InRange(removed, 2 * slack - count, 4 * slack);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ChargeBuffers(int count, int bytes) =>
        GC.KeepAlive(Enumerable.Range(0, count).Select(_ => new TileLayer<byte>(bytes)).ToArray());

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long HeldWithARowBlock(int textUnits)
    {
        TileObject[] items = [new() { ArchetypeId = new string('a', textUnits) }];
        var block = new TileRowWriter().Write(items);
        long held = TileNativePressure.Process.Held;
        GC.KeepAlive(block);
        return held;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long HeldWithFiveBuffers()
    {
        var layers = Enumerable.Range(0, 4).Select(_ => new TileLayer<short>(Odd)).ToArray();
        var copy = layers[0].Copy();
        layers[0][1] = 5;
        long held = TileNativePressure.Process.Held;
        GC.KeepAlive(layers);
        GC.KeepAlive(copy);
        return held;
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
        string empty = Path.Combine(Path.GetDirectoryName(world)!, "empty-world");
        var document = new TileWorldDocument { Id = "empty", PlaneCount = 2 };
        document.AddObject("tree", document.GetOrCreateRegion(default).Coord.OriginX + 1, 2, 0, 1);
        document.SetMarker("spawn", 3, 3, 0);
        bool dirty = document.GetRegion(default)!.Dirty;
        Assert.Equal(NativeProbeStatus.LoadFailed,
            Assert.Throws<NativeLibraryUnavailableException>(() => TileWorldFile.Save(document, empty)).Reason);
        Assert.False(Directory.Exists(empty));
        Assert.Equal((2, 3f, 0), (document.PlaneCount, document.PlaneHeight, document.GetUnderlay(5, 5, 0)));
        Assert.Equal(NativeProbeStatus.LoadFailed,
            Assert.Throws<NativeLibraryUnavailableException>(() => document.CornerHeightCm(5, 5, 0)).Reason);
        Assert.Equal("tree", Assert.Single(document.AllObjects()).ArchetypeId);

        var region = document.GetRegion(default)!;
        Action[] first =
        [
            () => _ = new TileLayer<short>(Count), () => _ = new TileLayer<byte>(0), () => _ = new TileLayer<ushort>(new ushort[3]),
            () => region.Planes[0].Settings = [.. new byte[Count]],
            () => document.SetUnderlay(1, 1, 0, 3), () => document.SetOverlay(1, 1, 1, 3),
            () => document.SetOverlayShape(1, 1, 0, TileOverlayShape.CornerQuarter), () => document.SetOverlayRotation(1, 1, 0, 2),
            () => document.SetSettings(1, 1, 0, TileSettings.Blocked), () => document.SetCornerHeightCm(1, 1, 0, 5),
            () => document.SetCornerHeightCm(1, 1, 1, 5), () => document.FillDerivedHeights(region, 1),
            () => TileWorldFile.Load(world), () => TileWorldFile.Load(empty),
            () => TileWorldSource.Open(world), () => TileWorldFiles.Open(empty),
        ];
        foreach (var make in first)
        {
            var refusal = Assert.Throws<NativeLibraryUnavailableException>(make);
            Assert.Equal(NativeProbeStatus.LoadFailed, refusal.Reason);
            Assert.Equal(dirty, region.Dirty);
            Assert.All(region.Planes, plane => Assert.True(plane.IsEmpty));
        }
        CheckEditsWithoutLibrary();
        CheckQuestionsWithoutLibrary();
        CheckRowsWithoutLibrary();

        // A creation that failed has nothing to end, and its finalizer must not end the process either.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.Equal(0, TileNativeBlock.RefusedReleasesForTests);
    }

    private static void CheckQuestionsWithoutLibrary()
    {
        var empty = new TileWorldDocument();
        var world = TileNativeWorld.Of(empty);
        world.End();
        ulong at = empty.Now;
        Assert.Equal(NativeProbeStatus.LoadFailed, Assert.Throws<NativeLibraryUnavailableException>(() => world.Ask()).Reason);
        Assert.Equal(at, empty.Now);
        foreach (bool hasObject in new[] { false, true })
        {
            var doc = new TileWorldDocument();
            var region = doc.GetOrCreateRegion(default);
            doc.SetMarker("spawn", 2, 3, 0);
            if (hasObject) doc.AddObject("tree", 4, 5, 0, 0);
            at = doc.Now;
            var native = TileNativeWorld.Of(doc);
            Assert.Equal(NativeProbeStatus.LoadFailed, Assert.Throws<NativeLibraryUnavailableException>(() => native.Ask()).Reason);
            Assert.Equal(at, doc.Now);
            Assert.False(region.ObjectRows.IsMarked);
            Assert.False(region.MarkerRows.IsMarked);
            Assert.Null(native.Shown);
        }
    }

    private static void CheckRowsWithoutLibrary()
    {
        var doc = new TileWorldDocument { Id = "rows" };
        var region = doc.GetOrCreateRegion(default);
        doc.AddObject("tree", 1, 2, 0, 0);
        doc.SetMarker("spawn", 3, 4, 0);
        region.Objects[0].ArchetypeId = "shrub";
        region.Markers[0].Tags = ["entry"];
        ulong at = doc.Now;

        var refusal = Assert.Throws<NativeLibraryUnavailableException>(() => doc.Collect(null, null, new TileRowWriter()));
        Assert.Equal(NativeProbeStatus.LoadFailed, refusal.Reason);
        Assert.Equal(at, doc.Now);
        Assert.False(region.ObjectRows.IsMarked);
        Assert.False(region.MarkerRows.IsMarked);
        Assert.Equal("shrub", Assert.Single(doc.AllObjects()).ArchetypeId);
        Assert.Equal(new[] { "entry" }, Assert.Single(doc.AllMarkers()).Tags);
    }

    private static void CheckEditsWithoutLibrary()
    {
        var document = new TileWorldDocument { Id = "edits", PlaneCount = 2 };
        var region = document.GetOrCreateRegion(default);
        var tree = document.AddObject("tree", 1, 1, 0, 0);
        var before = (tree.Id, tree.ArchetypeId, tree.X, tree.Z, tree.Plane, tree.Rotation);
        region.Dirty = false;
        ulong at = document.Now;
        var catalogs = TileWorldCatalogs.Greybox();

        Assert.Equal(NativeProbeStatus.LoadFailed, Assert.Throws<NativeLibraryUnavailableException>(
            () => new TileEditingDocument(document, catalogs)).Reason);
        var remaining = Assert.Single(document.AllObjects());
        Assert.Equal(before, (remaining.Id, remaining.ArchetypeId, remaining.X, remaining.Z, remaining.Plane, remaining.Rotation));
        Assert.False(region.Dirty);
        Assert.Equal(at, document.Now);

        var collision = new TileCollisionMap(document.PlaneCount);
        Assert.Equal(NativeProbeStatus.LoadFailed, Assert.Throws<NativeLibraryUnavailableException>(
            () => collision.EnsureRegion(region.Coord)).Reason);
        Assert.Empty(collision.Regions);
    }
}
