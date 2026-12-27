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
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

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
        body.Planes[0].Heights = new(TileRegion.TileCount);
        body.Planes[0].Heights![0] = 7;
        return doc;
    }

    private static void Snapshot(uint step, ulong generation, ulong binding, bool borrowed, short? height = null,
        khaoz_tiles_admission_reason? denial = null)
    {
        var command = Assert.Single(TileOracleRunner.BridgeCases(), item => item.Step == step);
        TileOracleTests.CheckFixture(command);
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
        var region = read.CopyRegion(A);
        Assert.Equal(read.Generation, read.Admit(KHAOZ_TILES_REGION, A).generation);
        Snapshot(step, read.Generation, read.AdmittedBindingForTests, true, region.Planes[0].Heights![0], denial);
    }

    private static khaoz_tiles_admission_reason Denial(in TileNativeRead read,
        khaoz_tiles_operation operation, RegionCoord key = default) =>
        Refused<TileAdmissionException>(read, r => r.Admit(operation, key)).Reason;

    private static khaoz_tiles_admission_reason CatalogDenial(in TileNativeRead read, ulong binding) =>
        Refused<TileAdmissionException>(read, r => r.CheckCatalogBindingForTests(binding)).Reason;

    private static void FailCapture(TileWorldDocument doc, TileWorldCatalogs? catalog, uint? step = null)
    {
        doc.NativeMirror!.FailNextCaptureForTests();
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
        using var mirror = doc.StartNativeMirror();
        var a = new TileWorldCatalogs();
        var b = new TileWorldCatalogs();
        using var first = Read(doc, a, Full);
        Verify(10101, first);
        var identity = first.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED);
        using var second = Read(doc, b, Full);
        Verify(10102, second);
        Assert.Equal(identity, second.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Assert.True(first.SharesLineageForTests(second));
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, CatalogDenial(second, first.AdmittedBindingForTests));
        using var cleared = Read(doc, null, Full);
        Verify(10103, cleared);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE, Denial(cleared, KHAOZ_TILES_CATALOG));
        using var again = Read(doc, a, Full);
        Verify(10104, again);
        Assert.True(first.SharesLineageForTests(again));
        Assert.NotEqual(first.AdmittedBindingForTests, again.AdmittedBindingForTests);
        Assert.NotEqual(second.AdmittedBindingForTests, again.AdmittedBindingForTests);
        mirror.Dispose();
        Assert.Equal(identity, first.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Assert.Equal(second.Generation, second.Admit(KHAOZ_TILES_CATALOG).generation);
    }

    [NativeFact]
    public async Task FailedCaptureCannotServeAnOldMatchOrReplayTheCommittedBase()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        var a = new TileWorldCatalogs();
        var b = new TileWorldCatalogs();
        using var release = new ManualResetEventSlim();
        var retained = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var earlier = Task.Run(() =>
        {
            using var old = Read(doc, a, Full);
            retained.SetResult(old.AdmittedBindingForTests);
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
            Assert.NotEqual(old, fresh.AdmittedBindingForTests);
            Assert.Equal(KHAOZ_TILES_WRONG_BINDING, CatalogDenial(fresh, old));
        }
        finally
        {
            release.Set();
            await earlier;
        }
    }

    [NativeFact]
    public unsafe void FirstCaptureFailureKeepsTheOriginalLineageAndPendingInventory()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        FailCapture(doc, null);
        var pending = mirror.PendingForTests;
        khaoz_worldstore_lease_info lease;
        int status = khaoz_worldstore_lease_current(pending.lineage, &lease);
        if (status == (int)KHAOZ_OK) khaoz_worldstore_release_lease(lease.lease);
        Assert.Equal((int)KHAOZ_ERROR_WRONG_KIND, status);
        Assert.NotEqual(0UL, doc.TileTracking!.PendingSerialForTests(A));
        using var current = Read(doc, null, Full);
        Assert.True(current.MatchesLineageForTests(pending.lineage));
        Assert.Equal(pending.generation, current.Admit(KHAOZ_TILES_REGION, A).generation);
        Assert.Equal(0UL, doc.TileTracking.PendingSerialForTests(A));
    }

    [NativeFact]
    public void FailedAdoptionKeepsTheCommitPendingUntilTheNextReadFinishesItOnce()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        using var full = Read(doc, null, Full);
        var journal = doc.TileTracking!;
        doc.GetRegion(A)!.Planes[0].Heights![0] = 17;
        journal.FailNextAdoptionForTests();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var unexpected = Read(doc, null, OnlyA);
        });
        var pending = mirror.PendingForTests;
        Assert.NotEqual(0UL, pending.generation);
        ulong serial = journal.PendingSerialForTests(A);
        Assert.NotEqual(0UL, serial);
        Assert.True(full.SharesBaselineForTests(journal));
        using var scoped = Read(doc, null, OnlyA);
        Assert.Equal(pending.generation, scoped.Generation);
        Assert.Equal(0UL, mirror.PendingForTests.generation);
        Assert.Equal(serial, scoped.IncludedForTests(A));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        Assert.True(scoped.SharesBaselineForTests(journal));
        Assert.Equal(17, scoped.CopyRegion(A).Planes[0].Heights![0]);
        Assert.Equal(7, full.CopyRegion(A).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void MatchingRecaptureAdoptsThePendingGenerationExactlyOnce()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        using var old = Read(doc, new(), Full);
        var replacement = new TileWorldCatalogs();
        FailCapture(doc, replacement, 10105);
        var pending = mirror.PendingForTests;
        FailCapture(doc, replacement, 10105);
        Assert.Equal(pending.binding, mirror.PendingForTests.binding);
        using var recovered = Read(doc, replacement, Full);
        Verify(10116, recovered);
        Assert.Equal(pending.binding, recovered.AdmittedBindingForTests);
        Assert.Equal(0UL, mirror.PendingForTests.generation);
        Assert.Equal(recovered.Generation, recovered.Admit(KHAOZ_TILES_CATALOG).generation);
    }

    [NativeFact]
    public void FurtherEditAfterFailureKeepsTheSwitchedCatalogAndOldBorrowSeparate()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        using var old = Read(doc, new(), Full);
        var replacement = new TileWorldCatalogs();
        FailCapture(doc, replacement, 10105);
        var pending = mirror.PendingForTests;
        doc.GetRegion(A)!.Planes[0].Heights![0] = 37;
        using var repaired = Read(doc, replacement, Full);
        Verify(10106, repaired);
        Assert.Equal(pending.binding, repaired.AdmittedBindingForTests);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(doc, replacement), repaired.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        Verify(10101, old);
    }

    [NativeFact]
    public void EqualBytesAfterRecaptureStillAdoptTheNewerSerialForTheSameKey()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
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
        Assert.Equal(17, current.CopyRegion(A).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void RejectedPatchLeavesTheOldBorrowAndEditsAvailableForRepair()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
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
        Assert.True(initial.SharesBaselineForTests(doc.TileTracking));
        Assert.Equal((1, doc.UnloadedRegionHashes.Count), doc.TileTracking.RetainedForTests);
        doc.UnloadedRegionHashes.Remove(A);
        doc.GetRegion(A)!.Planes[0].Heights![0] = 37;
        using var repaired = Read(doc, null, Full);
        Verify(10109, repaired);
        Assert.Equal(0UL, doc.TileTracking.PendingSerialForTests(A));
        Assert.True(repaired.SharesBaselineForTests(doc.TileTracking));
        Assert.Equal((0, 0), doc.TileTracking.RetainedForTests);
        Assert.Equal(7, initial.CopyRegion(A).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void ChangingPartialCoveragePublishesEvenForEqualCoveredBytes()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        using var body = Read(doc, null, OnlyA);
        using var height = Read(doc, null, Height);
        Assert.True(height.Generation > body.Generation);
        Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, Denial(height, KHAOZ_TILES_REGION, A));
        Assert.Equal(body.Generation, body.Admit(KHAOZ_TILES_REGION, A).generation);
        using var repeat = Read(doc, null, new([A], Layers: 1, Plane: 0));
        Assert.True(height.SharesPublicationForTests(repeat));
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
        using var mirror = doc.StartNativeMirror();
        using var original = Read(doc, null, Full);
        Verify(10112, original);
        string before = TileWorldHash.OfWorld(doc);
        var journal = doc.TileTracking!;
        Assert.True(doc.DeleteRegion(B));
        ulong deletion = journal.PendingSerialForTests(B);
        Assert.NotEqual(0UL, deletion);
        body.Planes[0].Heights![0] = 17;
        using var scoped = Read(doc, null, OnlyA);
        Assert.Equal(deletion, journal.PendingSerialForTests(B));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        Assert.True(scoped.IncludedForTests(A) > deletion);
        Verify(10113, scoped, Denial(scoped, KHAOZ_TILES_MEMBERSHIP, B));
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Denial(scoped, KHAOZ_TILES_RESIDENTS));
        FailCapture(doc, null, 10114);
        ulong removal = mirror.PendingForTests.generation;
        Assert.Equal(deletion, journal.PendingSerialForTests(B));
        body.Planes[0].Heights![0] = 37;
        using var repaired = Read(doc, null, Full);
        Verify(10115, repaired);
        Assert.Equal(0UL, journal.PendingSerialForTests(B));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        Assert.True(original.SharesLineageForTests(repaired));
        Assert.Equal(repaired.Generation, repaired.Admit(KHAOZ_TILES_RESIDENTS).generation);
        Assert.Equal((uint)KHAOZ_TILES_ABSENT, repaired.Admit(KHAOZ_TILES_MEMBERSHIP, B).membership);
        var after = repaired.CopyManifestForTests();
        Assert.Empty(after.Regions);
        Assert.Equal("gate", Assert.Single(after.Markers).Name);
        Assert.Equal(TileWorldHash.OfWorld(doc), repaired.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        var net = repaired.ChangesSinceForTests(original);
        var tombstone = Assert.Single(net, row => row.key.kind == 6 && row.key.x == B.Rx && row.key.z == B.Rz);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_REMOVED, (byte)KHAOZ_WORLDSTORE_EDIT, removal),
            (tombstone.kind, tombstone.cause, tombstone.generation));
        var edited = Assert.Single(net, row => row.key.kind == 1 && row.key.x == A.Rx && row.key.z == A.Rz);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_EDIT, repaired.Generation),
            (edited.kind, edited.cause, edited.generation));
        Assert.DoesNotContain(net, row => row.key.kind == 3);
        Assert.Equal(before, original.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        Assert.Equal((uint)KHAOZ_TILES_UNLOADED, original.Admit(KHAOZ_TILES_MEMBERSHIP, B).membership);
        var held = original.CopyManifestForTests();
        Assert.Equal(B.Rx, Assert.Single(held.Regions).Rx);
        Assert.Contains(held.Markers, marker => marker.Name == "dock");
        Verify(10113, scoped, Denial(scoped, KHAOZ_TILES_MEMBERSHIP, B));
    }

    [NativeFact]
    public void HeightOnlyBorrowStillDeniesCopyAndIdentityAfterAMarkerIsReplaced()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        var body = doc.GetRegion(A)!;
        body.Markers.Add(new() { Name = "gate" });
        body.Planes[0].Heights![0] = 37;
        using var partial = Read(doc, null, Height);
        CheckPartial(partial);
        body.Markers[0] = new() { Name = "repaired" };
        using var full = Read(doc, null, Full);
        Verify(10111, full);
        Assert.Equal(1, full.Admit(KHAOZ_TILES_FIELDS, A, layers: 1).canonical_valid);
        Assert.Equal("repaired", Assert.Single(full.CopyRegion(A).Markers).Name);
        Assert.Equal(TileWorldHash.OfWorld(doc), full.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        CheckPartial(partial);

        static void CheckPartial(in TileNativeRead read)
        {
            CheckMissingUnderlay(read);
            var fields = read.Admit(KHAOZ_TILES_FIELDS, A, layers: 1);
            Assert.Equal(0, fields.canonical_valid);
            Assert.Equal(read.Generation, fields.generation);
            var denial = Refused<TileAdmissionException>(read, r => r.CopyRegion(A));
            Snapshot(10110, read.Generation, read.AdmittedBindingForTests, true, denial: denial.Reason);
            Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Refused<TileAdmissionException>(read, r =>
                r.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD)).Reason);
        }
    }

    [NativeFact]
    public void CleanSaveDoesNotHideDirectChangesAndNarrowReadsCannotExpandThroughAFullHit()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var doc = World();
        using var mirror = doc.StartNativeMirror();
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
        Assert.True(current.SharesPublicationForTests(restricted));
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
        {
            using var narrowed = Read(doc, null, Height);
            narrowed.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD);
        }).Reason);
        CheckMissingUnderlay(restricted);
        Assert.Equal(7, old.CopyRegion(A).Planes[0].Heights![0]);
    }

    private static T Refused<T>(in TileNativeRead read, Action<TileNativeRead> attempt) where T : Exception
    {
        try
        {
            attempt(read);
        }
        catch (T error)
        {
            return error;
        }
        throw new Xunit.Sdk.XunitException($"Expected {typeof(T).Name}.");
    }

    private static void CheckMissingUnderlay(in TileNativeRead read)
    {
        var failure = Refused<TileAdmissionException>(read, r => r.Admit(KHAOZ_TILES_FIELDS, A, layers: 2));
        Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, failure.Reason);
        Assert.Equal(A, failure.Region);
        Assert.Equal(0, failure.Plane);
        Assert.Equal("underlay", failure.Field);
    }

    [NativeFact]
    public void HeightHitCannotCopyAnUnexaminedEditedMarkerFromTheFullSnapshot()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        var marker = doc.SetMarker("gate", 1, 2, 0);
        using var full = Read(doc, null, Full);
        marker.X = 9;
        using var height = Read(doc, null, Height);
        Assert.Equal(full.Generation, height.Admit(KHAOZ_TILES_FIELDS, A, layers: 1).generation);
        Assert.Equal(1, Assert.Single(full.CopyRegion(A).Markers).X);
        Assert.True(full.SharesPublicationForTests(height));
        Assert.Equal(0, height.Admit(KHAOZ_TILES_FIELDS, A, layers: 1).canonical_valid);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Denial(height, KHAOZ_TILES_REGION, B));
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE,
            Refused<TileAdmissionException>(height, r => r.CopyManifestForTests()).Reason);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE,
            Refused<TileAdmissionException>(height, r => r.ChangesSinceForTests(r)).Reason);
        var hidden = Refused<TileAdmissionException>(height, r => r.Admit(KHAOZ_TILES_FIELDS, A, markers: true));
        Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, hidden.Reason);
        Assert.Equal(A, hidden.Region);
        Assert.Null(hidden.Plane);
        Assert.Equal("markers", hidden.Field);
        var denied = Refused<TileAdmissionException>(height, r => r.CopyRegion(A));
        Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, denied.Reason);
        Assert.Equal(A, denied.Region);
        Assert.Null(denied.Plane);
        Assert.Equal("region", denied.Field);
        using var refreshed = Read(doc, null, Full);
        Assert.Equal(9, Assert.Single(refreshed.CopyRegion(A).Markers).X);
    }

    [NativeFact]
    public void CatalogOnlyRepeatKeepsUnloadedOmissionsWithoutEnteringTheWriter()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var seed = new TileWorldDocument { Id = "bridge", PlaneCount = 1 };
        seed.GetOrCreateRegion(B);
        TileWorldFile.Save(seed, files.Directory);
        var doc = TileWorldSource.Open(files.Directory).Document;
        var catalog = new TileWorldCatalogs();
        var scope = new TileReadScope([], AllResidents: true, Catalog: true);
        using var mirror = doc.StartNativeMirror();
        using var initial = Read(doc, catalog, scope);
        ulong serial = doc.TileTracking!.PendingSerialForTests(B);
        Assert.NotEqual(0UL, serial);
        var attempted = mirror.Gates.ObserveNextWriter();
        ulong generation = 0;
        void Compare()
        {
            using var repeat = Read(doc, catalog, scope);
            generation = repeat.Admit(KHAOZ_TILES_CATALOG).generation;
        }
        Compare();
        Assert.False(attempted.IsCompleted);
        AllocationMeasurement.NoPerCallAllocation("unchanged catalog with pending source", Compare);
        Assert.Equal(initial.Generation, generation);
        using var verified = Read(doc, catalog, scope);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE,
            Refused<TileAdmissionException>(verified, r => r.Admit(KHAOZ_TILES_RESIDENTS)).Reason);
        Assert.False(attempted.IsCompleted);
        Assert.Equal(serial, doc.TileTracking.PendingSerialForTests(B));
    }

    [NativeFact]
    public void DisposingCopiesReleasesOnlyTheirOwnAcquisition()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        var first = Read(doc, null, Full);
        var copy = first;
        first.Dispose();
        Refused<ObjectDisposedException>(copy, r => r.Admit(KHAOZ_TILES_REGION, A));
        Refused<ObjectDisposedException>(copy, r => r.CopyRegion(A));
        Refused<ObjectDisposedException>(copy, r => r.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        copy.Dispose();
        using var next = Read(doc, null, Full);
        Assert.Equal(next.Generation, next.Admit(KHAOZ_TILES_REGION, A).generation);
        var second = Read(doc, null, Height);
        var stale = second;
        second.Dispose();
        using var retained = Read(doc, null, Full);
        stale.Dispose();
        Refused<ObjectDisposedException>(stale, r => r.Admit(KHAOZ_TILES_FIELDS, A, layers: 1));
        Refused<ObjectDisposedException>(stale, r => _ = r.AdmittedBindingForTests);
        doc.GetRegion(A)!.Planes[0].Heights![0] = 37;
        using var replacement = Read(doc, null, Full);
        Assert.True(replacement.Generation > retained.Generation);
        next.Dispose();
        Assert.Equal(retained.Generation, retained.Admit(KHAOZ_TILES_REGION, A).generation);
    }

    [NativeFact]
    public void WarmFullAndScopedBorrowsAllocateNothing()
    {
        var doc = World();
        var catalog = new TileWorldCatalogs();
        using var mirror = doc.StartNativeMirror();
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
        using var mirror = doc.StartNativeMirror();
        var a = new TileWorldCatalogs();
        var b = new TileWorldCatalogs();
        using (var initial = Read(doc, a, Full)) Verify(10101, initial);
        using var release = new ManualResetEventSlim();
        Task held = mirror.Gates.HoldNextWriter(release);
        var writer = Task.Run(() =>
        {
            using var changed = Read(doc, b, Full);
            Verify(10102, changed);
        });
        Task reader = Task.CompletedTask;
        try
        {
            Assert.Same(held, await Task.WhenAny(held, writer));
            Task attempted = mirror.Gates.ObserveNextWriter();
            reader = Task.Run(() =>
            {
                using var unchanged = Read(doc, a, Full);
                Assert.False(attempted.IsCompleted);
                Verify(10107, unchanged);
            });
            Assert.Same(reader, await Task.WhenAny(reader, attempted));
        }
        finally
        {
            release.Set();
            await Task.WhenAll(writer, reader);
        }
    }

    [NativeFact]
    public async Task RetirementBetweenComparisonAndBorrowRetriesTheNewPublication()
    {
        var doc = World();
        using var mirror = doc.StartNativeMirror();
        var replacement = new TileWorldCatalogs();
        using (var initial = Read(doc, new(), Full)) Verify(10101, initial);
        using var release = new ManualResetEventSlim();
        Task held = mirror.Gates.HoldNextBorrow(release);
        var reader = Task.Run(() =>
        {
            using var read = Read(doc, null, OnlyA);
            using var selected = Read(doc, replacement, Full);
            Assert.True(read.SharesPublicationForTests(selected));
            Assert.Equal(selected.Generation, read.Admit(KHAOZ_TILES_REGION, A).generation);
            Verify(10108, selected);
        });
        try
        {
            Assert.Same(held, await Task.WhenAny(held, reader));
            using var changed = Read(doc, replacement, Full);
            Verify(10102, changed);
        }
        finally
        {
            release.Set();
            await reader;
        }
    }
}

public sealed partial class TileProductReadTests
{
    private static readonly TileReadScope Height = new([default], Layers: 1, Plane: 0);

    private static void Admitted(in TileNativeRead read)
    {
        ulong lease = read.ProductLease(out var context);
        Assert.Equal(read.Generation, Check(lease, context, KHAOZ_TILES_RESIDENTS));
    }

    private static T Denied<T>(in TileNativeRead read) where T : Exception => LegacyRefused<T>(read, borrow =>
    {
        var context = new khaoz_tiles_read_context { expected_lineage = 1, expected_binding = 1 };
        try
        {
            _ = borrow.ProductLease(out context);
        }
        finally
        {
            Assert.Equal(default, context);
        }
    });

    [NativeFact]
    public void NarrowBorrowCannotSpendFullCoverage()
    {
        var document = TileProductFixture.Complete();
        var catalogs = TileProductFixture.Catalogs();
        using var mirror = document.StartNativeMirror();
        var full = Read(document, catalogs, TileReadScope.Full);
        Admitted(full);
        TileReadScope[] narrower =
            [TileReadScope.Full with { Catalog = false }, TileReadScope.Full with { Clearance = false }, Height];
        foreach (var scope in narrower)
        {
            using var restricted = TileNativeMirror.Read(document, catalogs, scope);
            Assert.True(restricted.SharesPublicationForTests(full));
            Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Denied<TileAdmissionException>(restricted).Reason);
            Admitted(full);
        }

        var copy = full;
        Admitted(copy);
        using var sibling = Read(document, catalogs, TileReadScope.Full);
        copy.Dispose();
        using var reused = Read(document, catalogs, TileReadScope.Full);
        Denied<ObjectDisposedException>(full);
        Denied<ObjectDisposedException>(copy);
        Admitted(sibling);
        Admitted(reused);
    }

    [NativeFact]
    public void ValuesThatFailOnlyWhenReachedLeaveTheirWorldAdmissible()
    {
        var onePlane = OnePlane();
        using var mirror = onePlane.StartNativeMirror();
        using var held = Read(onePlane, null, TileReadScope.Full);
        Admitted(held);
        onePlane.PlaneCount = 2;
        using var edited = Read(onePlane, null, TileReadScope.Full);
        Assert.True(edited.Generation > held.Generation);
        Admitted(edited);
        Admitted(held);
        Assert.Equal(1, held.CopyManifestForTests().PlaneCount);
        Assert.Equal(2, edited.CopyManifestForTests().PlaneCount);
        Assert.Single(edited.CopyRegion(default).Planes);
    }

    private static T LegacyRefused<T>(in TileNativeRead read, Action<TileNativeRead> attempt) where T : Exception
    {
        try { attempt(read); }
        catch (T error) { return error; }
        throw new Xunit.Sdk.XunitException($"Expected {typeof(T).Name}.");
    }
}

public sealed partial class TileNativeWorldTests
{
    [NativeFact]
    public void ARegionCanChangeWhileBothNativeCopiesFollowTheWorld()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);
        var item = doc.AddObject("tree", Home.OriginX, Home.OriginZ, 0, 0);
        using var mirror = doc.StartNativeMirror();
        var world = TileNativeWorld.Of(doc);
        try
        {
            for (ushort i = 4; i <= 5; i++)
            {
                if (i == 4) _ = world.Ask();
                else { using var first = TileNativeMirror.Read(doc, null, TileReadScope.Full); }
                item.Tags = ["shared edit", i.ToString()];
                doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, i);
                using var legacy = TileNativeMirror.Read(doc, null, TileReadScope.Full);
                AssertRegion(doc.RequireRegion(Home.OriginX, Home.OriginZ), legacy.CopyRegion(Home));
                AssertRegion(doc.RequireRegion(Home.OriginX, Home.OriginZ), ReadRegion(world.Ask(), Home));
            }
        }
        finally { world.End(); }
    }
}
