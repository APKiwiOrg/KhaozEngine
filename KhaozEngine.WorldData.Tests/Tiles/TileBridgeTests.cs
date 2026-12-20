using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_membership;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_kind;
using static KhaozEngine.TileWorld.TileNativeMirror;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileBridgeTests
{
    private static readonly RegionCoord A = default, B = new(1, 0);
    private static readonly TileReadScope OnlyA = new([A], TileRegionRows.AllLayers, Objects: true, Markers: true);
    private static readonly TileReadScope Height = new([A], Layers: 1, Plane: 0);
    private static readonly TileReadScope Full = TileReadScope.Full;

    private static TileWorldDocument World()
    {
        var doc = new TileWorldDocument { Id = "bridge", PlaneCount = 1 };
        var body = doc.GetOrCreateRegion(A);
        body.Planes[0].Heights = new short[TileRegion.TileCount];
        body.Planes[0].Heights![0] = 7;
        return doc;
    }

    private static void Snapshot(uint step, ulong generation, ulong binding, bool borrowed, short? height = null,
        khaoz_tiles_admission_reason? denial = null)
    {
        var command = Assert.Single(TileOracleRunner.BridgeCases(), item => item.Step == step);
        TileOracleTests.CheckPending(command);
        var expected = TileRowCodec.EncodeFrame(step, TileOracleRunner.Evaluate(command));
        var actual = TileRowCodec.EncodeFrame(step,
        [
            new(1, TileFieldType.U64, generation),
            new(2, TileFieldType.Bool, binding != 0 ? 1u : 0u),
            new(3, TileFieldType.Bool, borrowed ? 1u : 0u),
            new(4, TileFieldType.I16, (ushort)height.GetValueOrDefault(), Present: height.HasValue),
            new(5, TileFieldType.U32, (uint)denial.GetValueOrDefault(), Present: denial.HasValue),
        ]);
        Assert.Null(TileRowCodec.FirstDifference(expected, actual));
    }

    private static void Verify(uint step, in TileNativeRead read, khaoz_tiles_admission_reason? denial = null)
    {
        Assert.Equal(TileLiveIssue.None, read.Reason);
        var region = Copy(read.LeaseForTests, read.Context.expected_lineage, A);
        var request = TilePatchTests.Request(default, KHAOZ_TILES_REGION);
        request.context = read.Context;
        Assert.Equal(read.Generation, TilePatchTests.Check(read.LeaseForTests, request).generation);
        Snapshot(step, read.Generation, read.Context.expected_binding, true, region.Planes[0].Heights![0], denial);
    }

    private static unsafe TileRegion Copy(ulong lease, ulong lineage, RegionCoord key)
    {
        var coord = new khaoz_tiles_region_coord { rx = key.Rx, rz = key.Rz };
        khaoz_tiles_region_buffers buffers = default;
        khaoz_tiles_region_counts counts;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_read_region(lease, coord, &buffers, &counts, &error);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, error);
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, status);
        Assert.Equal(lineage, counts.lineage);
        var rows = new byte[counts.rows_required];
        fixed (byte* dst = rows)
        {
            buffers = new() { rows = dst, row_capacity = (uint)rows.Length };
            status = khaoz_tiles_read_region(lease, coord, &buffers, &counts, &error);
            TileNativeRefusal.ThrowIfFailed(status, error);
        }
        Assert.Equal(lineage, counts.lineage);
        Assert.Equal((uint)rows.Length, counts.rows_written);
        var body = TileRegionRows.Decode(rows);
        Assert.Equal(key, body.Region.Coord);
        Assert.Equal(counts.revision, body.Revision);
        return body.Region;
    }

    internal static unsafe khaoz_worldstore_change[] Changes(ulong from, ulong to)
    {
        khaoz_worldstore_change_counts counts;
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_worldstore_read_changes(from, to, null, 0, &counts));
        var changes = new khaoz_worldstore_change[counts.required];
        fixed (khaoz_worldstore_change* rows = changes)
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_read_changes(from, to, rows, (uint)changes.Length, &counts));
        Assert.Equal((uint)changes.Length, counts.written);
        return changes;
    }

    private static khaoz_tiles_admission_reason Denial(ulong lease, khaoz_tiles_read_context context,
        khaoz_tiles_operation operation, RegionCoord key = default)
    {
        var request = TilePatchTests.Request(default, operation);
        request.context = context;
        request.rx = key.Rx;
        request.rz = key.Rz;
        return Assert.Throws<TileAdmissionException>(() => TilePatchTests.Check(lease, request)).Reason;
    }

    private static void FailCapture(TileWorldDocument doc, TileWorldCatalogs? catalog, uint? step = null)
    {
        doc.NativeMirror.FailNextCaptureForTests();
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var unexpected = Read(doc, catalog, Full);
        });
        var info = doc.NativeMirror.PendingForTests;
        if (step is { } id) Snapshot(id, info.generation, info.binding, false);
        else Assert.NotEqual(0UL, info.generation);
    }

    [NativeFact]
    public void EqualCatalogsSwitchClearAndReselectOnOneLineage()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        var a = new TileWorldCatalogs();
        var b = new TileWorldCatalogs();
        using var first = Read(doc, a, Full);
        Verify(10101, first);
        var identity = first.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED);
        using var second = Read(doc, b, Full);
        Verify(10102, second);
        Assert.Equal(identity, second.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Assert.Equal(first.Context.expected_lineage, second.Context.expected_lineage);
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Denial(second.LeaseForTests, first.Context, KHAOZ_TILES_CATALOG));
        using var cleared = Read(doc, null, Full);
        Verify(10103, cleared);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE, Denial(cleared.LeaseForTests, cleared.Context, KHAOZ_TILES_CATALOG));
        using var again = Read(doc, a, Full);
        Verify(10104, again);
        Assert.Equal(first.Context.expected_lineage, again.Context.expected_lineage);
        Assert.NotEqual(first.Context.expected_binding, again.Context.expected_binding);
        Assert.NotEqual(second.Context.expected_binding, again.Context.expected_binding);
        mirror.Dispose();
        Assert.Equal(identity, first.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Assert.Equal(second.Generation, second.Admit(KHAOZ_TILES_CATALOG).generation);
    }

    [NativeFact]
    public async Task FailedCaptureCannotServeAnOldMatchOrReplayTheCommittedBase()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        var a = new TileWorldCatalogs();
        var b = new TileWorldCatalogs();
        using var release = new ManualResetEventSlim();
        var retained = new TaskCompletionSource<khaoz_tiles_read_context>(TaskCreationOptions.RunContinuationsAsynchronously);
        var earlier = Task.Run(() =>
        {
            using var old = Read(doc, a, Full);
            retained.SetResult(old.Context);
            release.Wait();
            Verify(10101, old);
        });
        try
        {
            Assert.Same(retained.Task, await Task.WhenAny(retained.Task, earlier));
            var old = await retained.Task;
            FailCapture(doc, b, 10105);
            using var fresh = Read(doc, a, Full);
            Verify(10117, fresh);
            Assert.NotEqual(old.expected_binding, fresh.Context.expected_binding);
            Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Denial(fresh.LeaseForTests, old, KHAOZ_TILES_CATALOG));
        }
        finally
        {
            release.Set();
            await earlier;
        }
    }

    [NativeFact]
    public void FirstCaptureFailureKeepsTheOriginalLineageAndPendingInventory()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        FailCapture(doc, null);
        var pending = mirror.PendingForTests;
        Assert.NotEqual(0UL, doc.TileTracking!.PendingSerialForTests(A));
        using var current = Read(doc, null, Full);
        Assert.Equal(pending.lineage, current.Context.expected_lineage);
        Assert.Equal(pending.generation, current.Admit(KHAOZ_TILES_REGION, A).generation);
        Assert.Equal(0UL, doc.TileTracking.PendingSerialForTests(A));
    }

    [NativeFact]
    public void MatchingRecaptureAdoptsThePendingGenerationExactlyOnce()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        using var old = Read(doc, new(), Full);
        var replacement = new TileWorldCatalogs();
        FailCapture(doc, replacement, 10105);
        var pending = mirror.PendingForTests;
        FailCapture(doc, replacement, 10105);
        Assert.Equal(pending.binding, mirror.PendingForTests.binding);
        using var recovered = Read(doc, replacement, Full);
        Verify(10116, recovered);
        Assert.Equal(pending.binding, recovered.Context.expected_binding);
        Assert.Equal(0UL, mirror.PendingForTests.generation);
        Assert.Equal(recovered.Generation, recovered.Admit(KHAOZ_TILES_CATALOG).generation);
    }

    [NativeFact]
    public void FurtherEditAfterFailureKeepsTheSwitchedCatalogAndOldBorrowSeparate()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        using var old = Read(doc, new(), Full);
        var replacement = new TileWorldCatalogs();
        FailCapture(doc, replacement, 10105);
        var pending = mirror.PendingForTests;
        doc.GetRegion(A)!.Planes[0].Heights![0] = 37;
        using var repaired = Read(doc, replacement, Full);
        Verify(10106, repaired);
        Assert.Equal(pending.binding, repaired.Context.expected_binding);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(doc, replacement), repaired.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Verify(10101, old);
    }

    [NativeFact]
    public void EqualBytesAfterRecaptureStillAdoptTheNewerSerialForTheSameKey()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        var catalog = new TileWorldCatalogs();
        using var initial = Read(doc, catalog, Full);
        var body = doc.GetRegion(A)!;
        body.Planes[0].Heights![0] = 17;
        FailCapture(doc, catalog);
        var journal = doc.TileTracking!;
        ulong captured = journal.PendingSerialForTests(A);
        Assert.True(doc.DeleteRegion(A));
        doc.RestoreRegion(body);
        ulong restored = journal.PendingSerialForTests(A);
        Assert.True(restored > captured);
        using var current = Read(doc, catalog, Full);
        Assert.Equal(restored, current.IncludedForTests(A));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        Assert.Equal(initial.Generation + 1, current.Generation);
        Assert.Equal(17, Copy(current.LeaseForTests, current.Context.expected_lineage, A).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void RejectedPatchLeavesTheOldBorrowAndEditsAvailableForRepair()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        using var initial = Read(doc, null, Full);
        doc.UnloadedRegionHashes.Add(A, "conflict");
        var rejected = Assert.Throws<TileAdmissionException>(() =>
        {
            using var unexpected = Read(doc, null, Full);
        });
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, rejected.Reason);
        Assert.Equal(A, rejected.Region);
        Assert.Equal(0UL, mirror.PendingForTests.generation);
        Assert.NotEqual(0UL, doc.TileTracking!.PendingSerialForTests(A));
        doc.UnloadedRegionHashes.Remove(A);
        doc.GetRegion(A)!.Planes[0].Heights![0] = 37;
        using var repaired = Read(doc, null, Full);
        Verify(10109, repaired);
        Assert.Equal(0UL, doc.TileTracking.PendingSerialForTests(A));
        Assert.Equal(7, Copy(initial.LeaseForTests, initial.Context.expected_lineage, A).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void ChangingPartialCoveragePublishesEvenForEqualCoveredBytes()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        using var body = Read(doc, null, OnlyA);
        using var height = Read(doc, null, Height);
        Assert.True(height.Generation > body.Generation);
        Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, Denial(height.LeaseForTests, height.Context, KHAOZ_TILES_REGION, A));
        Assert.Equal(body.Generation, body.Admit(KHAOZ_TILES_REGION, A).generation);
        using var repeat = Read(doc, null, new([A], Layers: 1, Plane: 0));
        Assert.Equal(height.LeaseForTests, repeat.LeaseForTests);
    }

    [NativeFact]
    public void KnownOnlyDeletionSurvivesScopedAdoptionAndFailedFullCapture()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var seed = World();
        seed.SetMarker("gate", 1, 2, 0);
        seed.GetOrCreateRegion(B);
        seed.SetMarker("dock", TileRegion.Size, 0, 0);
        TileWorldFile.Save(seed, files.Directory);
        var source = TileWorldSource.Open(files.Directory);
        var doc = source.Document;
        var body = source.EnsureLoaded(A)!;
        Assert.Null(seed.TileTracking);
        Assert.Null(doc.TileTracking);
        using var mirror = doc.NativeMirror;
        using var original = Read(doc, null, Full);
        Verify(10112, original);
        string before = TileWorldHash.OfWorld(doc);
        ulong lineage = original.Context.expected_lineage;
        var journal = doc.TileTracking!;
        Assert.True(doc.DeleteRegion(B));
        ulong deletion = journal.PendingSerialForTests(B);
        Assert.NotEqual(0UL, deletion);
        body.Planes[0].Heights![0] = 17;
        using var scoped = Read(doc, null, OnlyA);
        Assert.Equal(deletion, journal.PendingSerialForTests(B));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        Assert.True(scoped.IncludedForTests(A) > deletion);
        Verify(10113, scoped, Denial(scoped.LeaseForTests, scoped.Context, KHAOZ_TILES_MEMBERSHIP, B));
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Denial(scoped.LeaseForTests, scoped.Context, KHAOZ_TILES_RESIDENTS));
        FailCapture(doc, null, 10114);
        ulong removal = mirror.PendingForTests.generation;
        Assert.Equal(deletion, journal.PendingSerialForTests(B));
        body.Planes[0].Heights![0] = 37;
        using var repaired = Read(doc, null, Full);
        Verify(10115, repaired);
        Assert.Equal(0UL, journal.PendingSerialForTests(B));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        Assert.Equal(lineage, repaired.Context.expected_lineage);
        Assert.Equal(repaired.Generation, repaired.Admit(KHAOZ_TILES_RESIDENTS).generation);
        Assert.Equal((uint)KHAOZ_TILES_ABSENT, repaired.Admit(KHAOZ_TILES_MEMBERSHIP, B).membership);
        var after = TileOriginalReader.CopyManifest(repaired.LeaseForTests, lineage).Rows.Manifest;
        Assert.Empty(after.Regions);
        Assert.Equal("gate", Assert.Single(after.Markers).Name);
        Assert.Equal(TileWorldHash.OfWorld(doc), repaired.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        var net = Changes(original.LeaseForTests, repaired.LeaseForTests);
        var tombstone = Assert.Single(net, row => row.key.kind == 6 && row.key.x == B.Rx && row.key.z == B.Rz);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_REMOVED, (byte)KHAOZ_WORLDSTORE_EDIT, removal),
            (tombstone.kind, tombstone.cause, tombstone.generation));
        var edited = Assert.Single(net, row => row.key.kind == 1 && row.key.x == A.Rx && row.key.z == A.Rz);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_EDIT, repaired.Generation),
            (edited.kind, edited.cause, edited.generation));
        Assert.DoesNotContain(net, row => row.key.kind == 3);
        Assert.Equal(before, original.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        Assert.Equal((uint)KHAOZ_TILES_UNLOADED, original.Admit(KHAOZ_TILES_MEMBERSHIP, B).membership);
        var held = TileOriginalReader.CopyManifest(original.LeaseForTests, lineage).Rows.Manifest;
        Assert.Equal(B.Rx, Assert.Single(held.Regions).Rx);
        Assert.Contains(held.Markers, marker => marker.Name == "dock");
        Verify(10113, scoped, Denial(scoped.LeaseForTests, scoped.Context, KHAOZ_TILES_MEMBERSHIP, B));
    }

    [NativeFact]
    public void HeightOnlyBorrowStillDeniesCopyAndIdentityAfterNullMarkerRepair()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        var body = doc.GetRegion(A)!;
        body.Markers.Add(null!);
        body.Planes[0].Heights![0] = 37;
        using var partial = Read(doc, null, Height);
        CheckPartial(partial);
        body.Markers[0] = new() { Name = "repaired" };
        using var full = Read(doc, null, Full);
        Verify(10111, full);
        Assert.Equal(1, full.Admit(KHAOZ_TILES_FIELDS, A, layers: 1).canonical_valid);
        Assert.Equal("repaired", Assert.Single(Copy(full.LeaseForTests, full.Context.expected_lineage, A).Markers).Name);
        Assert.Equal(TileWorldHash.OfWorld(doc), full.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        CheckPartial(partial);

        static void CheckPartial(in TileNativeRead read)
        {
            ulong token = read.LeaseForTests;
            var context = read.Context;
            var fields = read.Admit(KHAOZ_TILES_FIELDS, A, layers: 1);
            Assert.Equal(0, fields.canonical_valid);
            Assert.Equal(read.Generation, fields.generation);
            var denial = Assert.Throws<TileAdmissionException>(() => Copy(token, context.expected_lineage, A));
            Snapshot(10110, read.Generation, context.expected_binding, true, denial: denial.Reason);
            Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
                TileIdentityDigest.Read(token, context, KHAOZ_TILES_IDENTITY_WORLD, null, default)).Reason);
        }
    }

    [NativeFact]
    public void CleanSaveDoesNotHideDirectChangesAndNarrowReadsCannotExpandThroughAFullHit()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var doc = World();
        using var mirror = doc.NativeMirror;
        var body = doc.GetRegion(A)!;
        TileWorldFile.Save(doc, files.Directory);
        Assert.Null(doc.TileTracking);
        using var old = Read(doc, null, Full);
        body.Planes[0].Heights![0] = 37;
        Assert.False(body.Dirty);
        using var current = Read(doc, null, Full);
        Verify(10109, current);
        using var restricted = Read(doc, null, Height);
        Assert.Equal(current.Generation, restricted.Admit(KHAOZ_TILES_FIELDS, A, layers: 1).generation);
        Assert.Equal(current.LeaseForTests, restricted.LeaseForTests);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
        {
            using var narrowed = Read(doc, null, Height);
            narrowed.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD);
        }).Reason);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
        {
            using var narrowed = Read(doc, null, Height);
            narrowed.Admit(KHAOZ_TILES_FIELDS, A, layers: 2);
        }).Reason);
        Assert.Equal(7, Copy(old.LeaseForTests, old.Context.expected_lineage, A).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void UnrepresentableRequiredPlaneDoesNotPreventHeightInAnotherPlane()
    {
        var doc = new TileWorldDocument { PlaneCount = 2 };
        var body = doc.GetOrCreateRegion(A);
        body.Planes[1] = null!;
        using var mirror = doc.NativeMirror;
        using var refused = Read(doc, null, Full);
        Assert.Equal(TileLiveIssue.NullPlane, refused.Reason);
        Assert.Equal(0UL, refused.Generation);
        using var scoped = Read(doc, null, Height);
        Assert.Equal(scoped.Generation, scoped.Admit(KHAOZ_TILES_FIELDS, A, layers: 1).generation);
        body.Planes[1] = new();
        using var repaired = Read(doc, null, Full);
        Assert.Equal(TileLiveIssue.None, repaired.Reason);
        Assert.Equal(repaired.Generation, repaired.Admit(KHAOZ_TILES_FIELDS, A, plane: 1, layers: 1).generation);
    }

    [NativeFact]
    public void WarmFullAndScopedBorrowsAllocateNothing()
    {
        var doc = World();
        var catalog = new TileWorldCatalogs();
        using var mirror = doc.NativeMirror;
        using var initial = Read(doc, catalog, Full);
        ulong generation = 0, scopedGeneration = 0;
        void Compare()
        {
            using var full = Read(doc, catalog, Full);
            using var scoped = Read(doc, null, Height);
            generation = full.Generation;
            scopedGeneration = scoped.Generation;
        }
        Compare();
        AllocationMeasurement.NoPerCallAllocation("full and scoped tile publication", Compare);
        Assert.Equal(initial.Generation, generation);
        Assert.Equal(generation, scopedGeneration);
    }

    [NativeFact]
    public async Task UnchangedReaderFinishesWhileTheSlowWriterHoldsTheGate()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        var a = new TileWorldCatalogs();
        var b = new TileWorldCatalogs();
        using (var initial = Read(doc, a, Full)) Verify(10101, initial);
        using var release = new ManualResetEventSlim();
        Task held = mirror.HoldNextWriterForTests(release);
        var writer = Task.Run(() =>
        {
            using var changed = Read(doc, b, Full);
            Verify(10102, changed);
        });
        try
        {
            Assert.Same(held, await Task.WhenAny(held, writer));
            using var unchanged = Read(doc, a, Full);
            Verify(10107, unchanged);
        }
        finally
        {
            release.Set();
            await writer;
        }
    }

    [NativeFact]
    public async Task RetirementBetweenComparisonAndBorrowRetriesTheNewPublication()
    {
        var doc = World();
        using var mirror = doc.NativeMirror;
        using (var initial = Read(doc, new(), Full)) Verify(10101, initial);
        using var release = new ManualResetEventSlim();
        Task held = mirror.HoldNextBorrowForTests(release);
        var reader = Task.Run(() =>
        {
            using var read = Read(doc, null, OnlyA);
            Verify(10108, read);
        });
        try
        {
            Assert.Same(held, await Task.WhenAny(held, reader));
            using var replacement = Read(doc, new(), Full);
            Verify(10102, replacement);
        }
        finally
        {
            release.Set();
            await reader;
        }
    }
}
