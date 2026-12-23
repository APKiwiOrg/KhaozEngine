using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.TileWorld.TileCollisionFlags;
using static KhaozEngine.TileWorld.TileMapMirror;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Reads live collision maps through their native mirror and compares every copy with the live map and the oracle.</summary>
[Collection("AllocSensitive")]
public sealed class TileMapBridgeTests
{
    private static readonly RegionCoord A = default, B = new(1, 0), C = new(-1, 2);
    private static readonly TileCoord Post = new(5, 6, 1);

    /// <summary>Two planes over A and B, with one wall on the post.</summary>
    private static TileCollisionMap World()
    {
        var map = new TileCollisionMap(2);
        map.EnsureRegion(A);
        map.EnsureRegion(B);
        Add(map, Post, WallN);
        return map;
    }

    private static void Add(TileCollisionMap map, TileCoord tile, TileCollisionFlags flags) => map.Or(tile.X, tile.Z, tile.Plane, flags);

    private static void Wipe(TileCollisionMap map, TileCoord tile) => map.Clear(new(tile.X, tile.Z, 1, 1), tile.Plane);

    private static TileCollisionFlags At(TileCollisionMap map, TileCoord tile) => map.Get(tile.X, tile.Z, tile.Plane);

    /// <summary>Compares through the public map reads alone, so nothing that the mirror reports about itself counts.</summary>
    private static void AssertHolds(TileMapParityTests.MapRows expected, in TileMapRead read) =>
        TileMapParityTests.AssertRows(expected, TileMapParityTests.Capture(read.Copy()));

    private static ulong FailCapture(TileCollisionMap map)
    {
        var mirror = map.StartNativeMirror();
        mirror.FailNextCaptureForTests();
        Unreadable<InvalidOperationException>(map);
        return mirror.PendingForTests.generation;
    }

    private static T Unreadable<T>(TileCollisionMap map) where T : Exception => Assert.Throws<T>(() =>
    {
        using var unexpected = Read(map);
    });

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

    [NativeFact]
    public void FailedMapCaptureRepairsBeforeReusingAnOldMatch()
    {
        var map = World();
        using var mirror = map.StartNativeMirror();
        using var held = Read(map);
        var original = TileMapParityTests.Capture(map);

        Add(map, Post, WallE);
        map.RemoveRegion(B);
        ulong committed = FailCapture(map);
        Assert.Equal(held.Generation + 1, committed);
        using var finished = Read(map);
        Assert.Equal(committed, finished.Generation);
        Assert.Equal(WallN | WallE, At(finished.Copy(), Post));
        var middle = TileMapParityTests.Capture(map);
        AssertHolds(middle, finished);

        // Undone after the failed read, so the live map equals the older publication again but not the native head.
        Add(map, new(9, 9, 0), Blocked);
        committed = FailCapture(map);
        Wipe(map, new(9, 9, 0));
        using var repaired = Read(map);
        Assert.Equal(TileCollisionFlags.None, At(repaired.Copy(), new(9, 9, 0)));
        AssertHolds(middle, repaired);
        Assert.Equal(committed + 1, repaired.Generation);

        AssertHolds(original, held);
        var control = World();
        using var controlMirror = control.StartNativeMirror();
        using var fresh = Read(control);
        AssertHolds(original, fresh);
    }

    [NativeFact]
    public void RefusedPatchKeepsEveryChangeForTheNextRead()
    {
        var map = World();
        using var mirror = map.StartNativeMirror();
        mirror.RefuseNextPatchForTests();
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Unreadable<TileAdmissionException>(map).Reason);
        Assert.Equal(1UL, FailCapture(map));
        map.EnsureRegion(C);
        using var first = Read(map);
        var original = TileMapParityTests.Capture(map);
        Assert.Equal(2UL, first.Generation);
        AssertHolds(original, first);

        Wipe(map, Post);
        map.RemoveRegion(A);
        mirror.RefuseNextPatchForTests();
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Unreadable<TileAdmissionException>(map).Reason);
        Assert.Equal(0UL, mirror.PendingForTests.generation);
        Add(map, new(-64, 128, 0), WallS);
        using var next = Read(map);
        Assert.Equal(first.Generation + 1, next.Generation);
        Assert.Equal([B, C], next.Copy().Regions);
        AssertHolds(TileMapParityTests.Capture(map), next);
        AssertHolds(original, first);
    }

    private readonly record struct Query(TileCoord Tile, TileDirection Direction, int BodySize)
    {
        internal static Query Take(BinaryReader payload, uint operation) => new(
            new(payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32()),
            operation == MovementOracle.CanStepOperation ? (TileDirection)checked((byte)payload.ReadUInt32()) : default,
            operation is MovementOracle.CanStandOperation or MovementOracle.CanStepOperation ? payload.ReadInt32() : 0);

        internal TileRow[] Ask(in TileMapRead read, TileCollisionMap copy, uint operation)
        {
            if (operation is MapOracle.FlagsAt or MapOracle.KeyOrder)
                return [new(1, TileFieldType.Bool, copy.HasRegion(Tile.Region) ? 1u : 0u), new(2, TileFieldType.U16, (ushort)At(copy, Tile))];
            try
            {
                bool allowed = operation == MovementOracle.CanStepOperation
                    ? read.CanStep(Tile, Direction, BodySize) : read.CanStand(Tile, BodySize);
                return [new(1, TileFieldType.Bool, allowed ? 1u : 0u)];
            }
            catch (ArgumentOutOfRangeException error)
            {
                return TileOutcomeRows.Failure(error);
            }
        }
    }

    [NativeFact]
    public void MirroredEditsAnswerEveryCollisionStepAsTheOracle()
    {
        TileCommand[] commands = [.. MapOracle.Cases(), .. MovementOracle.Cases()];
        Assert.All(commands, command => Assert.InRange(command.Step, 16001u, 16199u));
        foreach (var command in commands)
        {
            using var payload = new BinaryReader(new MemoryStream(command.Payload));
            uint operation = payload.ReadUInt32();
            var map = new TileCollisionMap(payload.ReadInt32());
            using var mirror = map.StartNativeMirror();
            Query[] queries = TileMapParityTests.Many(payload, () => Query.Take(payload, operation));
            List<TileRow> rows = [];
            AddPatch();
            TileOracleTests.AssertRows(command, [.. rows]);

            // Every read stays borrowed until all later patches are published.
            void AddPatch()
            {
                if (payload.BaseStream.Position == payload.BaseStream.Length) return;
                TileMapParityTests.Apply(payload, map);
                using var read = Read(map);
                AddPatch();
                var copy = read.Copy();
                List<TileRow> patch = [];
                foreach (var query in queries) patch.AddRange(query.Ask(read, copy, operation));
                if (operation == MapOracle.KeyOrder)
                {
                    patch.Add(new(3, TileFieldType.U32, (uint)copy.Regions.Count));
                    foreach (var region in copy.Regions)
                    {
                        patch.Add(new(4, TileFieldType.I32, (uint)region.Rx));
                        patch.Add(new(5, TileFieldType.I32, (uint)region.Rz));
                    }
                }
                rows.InsertRange(0, patch);
            }
        }
    }

    [NativeFact]
    public void EditsThatChangeNothingStayOffTheWriterAndWarmReadsAllocateNothing()
    {
        var map = World();
        AllocationMeasurement.NoPerCallAllocation("edits without a mirror", () =>
        {
            Add(map, Post, Blocked);
            Wipe(map, Post);
            Add(map, Post, WallN);
            map.EnsureRegion(A);
            map.RemoveRegion(C);
        });
        Assert.Null(map.NativeMirror);
        using var initial = Read(map);
        using var mirror = map.NativeMirror!;
        var original = TileMapParityTests.Capture(map);
        AssertHolds(original, initial);
        Task attempted = mirror.Gates.ObserveNextWriter();

        map.EnsureRegion(A);
        map.RemoveRegion(C);
        Add(map, Post, WallN);
        Add(map, Post, TileCollisionFlags.None);
        Add(map, new(-1, 0, 0), Blocked);
        map.Clear(new(-3, 0, 5, 3), 0);
        map.Clear(new(Post.X, Post.Z, 0, 1), Post.Plane);
        foreach (int plane in (int[])[-1, 2])
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => map.Or(0, 0, plane, Blocked));
            Assert.Throws<ArgumentOutOfRangeException>(() => map.Clear(A.Rect, plane));
        }
        Assert.Throws<InvalidOperationException>(() => map.Clear(new(int.MaxValue, 0, 2, 1), 0));

        bool stands = false;
        void Warm()
        {
            using var read = Read(map);
            stands = read.CanStand(Post, 1) && read.CanStep(Post, TileDirection.S, 1);
        }
        Warm();
        AllocationMeasurement.NoPerCallAllocation("unchanged collision map", Warm);
        Assert.True(stands);
        using var repeat = Read(map);
        Assert.True(initial.SharesPublicationForTests(repeat));
        Assert.False(attempted.IsCompleted);
        AssertHolds(original, repeat);

        Add(map, Post, Blocked);
        using var changed = Read(map);
        Assert.True(attempted.IsCompleted);
        Assert.Equal(initial.Generation + 1, changed.Generation);
        Assert.False(changed.CanStand(Post, 1));
    }

    [NativeFact]
    public void RestoredRegionsKeepTheGenerationThatAlreadyHoldsThem()
    {
        var map = World();
        using var initial = Read(map);
        using var mirror = map.NativeMirror!;
        var original = TileMapParityTests.Capture(map);

        Add(map, new(70, 3, 0), WallW);
        Wipe(map, new(70, 3, 0));
        map.EnsureRegion(C);
        map.RemoveRegion(C);
        map.RemoveRegion(B);
        map.EnsureRegion(B);
        using var restored = Read(map);
        Assert.False(initial.SharesPublicationForTests(restored));
        Assert.Equal(initial.Generation, restored.Generation);
        AssertHolds(original, restored);

        map.RemoveRegion(A);
        map.EnsureRegion(A);
        using var emptied = Read(map);
        Assert.Equal(initial.Generation + 1, emptied.Generation);
        Assert.Equal(TileCollisionFlags.None, At(emptied.Copy(), Post));
        AssertHolds(TileMapParityTests.Capture(map), emptied);

        // Same regions and flags, but the freed slots give the keys another order.
        map.RemoveRegion(A);
        map.RemoveRegion(B);
        map.EnsureRegion(A);
        map.EnsureRegion(B);
        using var reordered = Read(map);
        Assert.Equal([B, A], reordered.Copy().Regions);
        Assert.Equal(emptied.Generation + 1, reordered.Generation);
        AssertHolds(TileMapParityTests.Capture(map), reordered);
        AssertHolds(original, restored);
    }

    [NativeFact]
    public void EndedMapReadsCannotReleaseAnotherBorrow()
    {
        var map = World();
        var original = TileMapParityTests.Capture(map);
        Refused<InvalidOperationException>(default, read => read.Borrow(out _));
        var first = Read(map);
        using var mirror = map.NativeMirror!;
        var stale = first;
        first.Dispose();
        Refused<ObjectDisposedException>(stale, read => read.Borrow(out _));
        Refused<ObjectDisposedException>(stale, read => read.CanStand(Post, 1));
        Refused<ObjectDisposedException>(stale, read => read.CanStep(Post, TileDirection.S, 1));
        Refused<ObjectDisposedException>(stale, read => read.Copy());

        // The second borrow reuses the first one's slot, and only its own copies can end it.
        using var kept = Read(map);
        stale.Dispose();
        first.Dispose();
        Wipe(map, Post);
        using (var next = Read(map)) Assert.True(next.CanStep(Post, TileDirection.N, 1));
        mirror.Dispose();
        ulong lease = kept.Borrow(out var context);
        TileMapParityTests.AssertRows(original, TileMapParityTests.Copy(lease, context));
        Assert.False(kept.CanStep(Post, TileDirection.N, 1));
        AssertHolds(original, kept);

        Unreadable<ObjectDisposedException>(map);
        Add(map, Post, WallS);
        Assert.Equal(WallS, At(map, Post));
    }

    [NativeFact]
    public async Task ReadersThatWaitForARefreshShareItsPublication()
    {
        var map = World();
        using var mirror = map.StartNativeMirror();
        ulong initial = Generation();
        Add(map, Post, WallE);
        using var release = new ManualResetEventSlim();
        Task held = mirror.Gates.HoldNextWriter(release);
        var writer = Task.Run(Generation);
        Task<ulong> waiter = writer;
        Task again = Task.CompletedTask;
        try
        {
            Assert.Same(held, await Task.WhenAny(held, writer));
            Task attempted = mirror.Gates.ObserveNextWriter();
            again = mirror.Gates.HoldNextWriter(release);
            waiter = Task.Run(Generation);
            Assert.Same(attempted, await Task.WhenAny(attempted, waiter));
        }
        finally
        {
            release.Set();
            await Task.WhenAll(writer, waiter);
        }
        Assert.Equal((initial + 1, initial + 1), (await writer, await waiter));
        Assert.False(again.IsCompleted);

        ulong Generation()
        {
            using var read = Read(map);
            return read.Generation;
        }
    }

    [NativeFact]
    public async Task ReaderCaughtByAnEditRetriesOnTheNewPublication()
    {
        var map = World();
        using var mirror = map.StartNativeMirror();
        using (var initial = Read(map)) Assert.Equal(1UL, initial.Generation);
        await Catch(TileCollisionFlags.CornerNE, () =>
        {
            using var next = Read(map);
            return next.Generation;
        });
        await Catch(TileCollisionFlags.CornerSW, () => FailCapture(map));

        async Task Catch(TileCollisionFlags corner, Func<ulong> publish)
        {
            using var release = new ManualResetEventSlim();
            Task held = mirror.Gates.HoldNextBorrow(release);
            var reader = Task.Run(() =>
            {
                using var read = Read(map);
                return (read.Generation, At(read.Copy(), Post) & corner);
            });
            ulong generation = 0;
            try
            {
                Assert.Same(held, await Task.WhenAny(held, reader));
                Add(map, Post, corner);
                generation = publish();
            }
            finally
            {
                release.Set();
                await reader;
            }
            Assert.Equal((generation, corner), await reader);
        }
    }
}
