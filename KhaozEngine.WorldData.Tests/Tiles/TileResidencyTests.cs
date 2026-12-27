using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_membership;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_kind;
using static KhaozEngine.Tests.WorldData.TilePatchTests;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.ResidencyOracle;
using static KhaozEngine.TileWorld.TileBlockAction;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileResidencyTests
{
    private static readonly RegionCoord A = default, B = new(1, 0);
    private static readonly TileReadScope OnlyA = new([A], TileRegionRows.AllLayers, Objects: true, Markers: true);

    private static TileWorldSource Open(string directory)
    {
        var doc = new TileWorldDocument { Id = "tracked", PlaneCount = 1 };
        doc.GetOrCreateRegion(A);
        doc.SetMarker("gate", 1, 2, 0, ["north"]);
        doc.GetOrCreateRegion(B);
        doc.SetMarker("dock", TileRegion.Size, 0, 0);
        TileWorldFile.Save(doc, directory);
        Assert.Null(doc.TileTracking);
        return TileWorldSource.Open(directory);
    }

    private sealed record Attempt(TileResidencyJournal Journal, TileLiveImage Image, TileJournalBatch Batch)
    {
        internal ImmutableArray<TileJournalEntry> Entries => Batch.Entries;

        internal void Adopt() =>
            Journal.Acknowledge(Image, Entries.Select(row => new TileJournalPair(row.Key, row.Serial)).ToArray());
    }

    private static Attempt Capture(TileResidencyJournal journal, TileWorldDocument doc, in TileReadScope scope)
    {
        var image = TileLiveImage.Capture(doc, null, scope);
        return new(journal, image, journal.CaptureImage(image));
    }

    [Theory]
    [InlineData(10001u)]
    [InlineData(10002u)]
    [InlineData(10003u)]
    [InlineData(11001u)]
    [InlineData(11002u)]
    [InlineData(11003u)]
    [InlineData(12001u)]
    [InlineData(12002u)]
    [InlineData(13001u)]
    [InlineData(13002u)]
    public void TrackedSourceMatchesFrozenResidencyRows(uint step)
    {
        var command = Assert.Single(Cases(), item => item.Step == step);
        TileOracleTests.CheckFixture(command);
        ReplayResidency(command, publish: false);
    }

    internal static TileRowFrame ReplayResidency(TileCommand command, bool publish)
    {
        uint step = command.Step;
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var journal = doc.StartTileTracking();
        Assert.Same(journal, doc.StartTileTracking());
        using var mirror = publish ? doc.StartNativeMirror() : null;
        if (publish)
        {
            using var initial = TileNativeMirror.Read(doc, null, TileReadScope.Full);
            Assert.Equal((uint)KHAOZ_TILES_UNLOADED, initial.Admit(KHAOZ_TILES_MEMBERSHIP, A).membership);
        }
        else Capture(journal, doc, TileReadScope.Full).Adopt();
        TileRegion? deleted = null;
        TileWorldRefusal? reason = null;
        RegionCoord? refusedRegion = null;
        foreach (byte operation in command.Payload)
        {
            switch (operation)
            {
                case Load:
                    Assert.NotNull(source.EnsureLoaded(A));
                    break;
                case Move:
                    doc.SetMarker("gate", 9, 2, 0, ["north"]);
                    break;
                case Save:
                    TileWorldFile.Save(doc, source.Directory);
                    break;
                case Unload:
                    if (doc.GetRegion(A)!.Dirty)
                    {
                        var error = Assert.Throws<TileWorldException>(() => source.Unload(A));
                        Assert.Equal(A, error.Region);
                        reason = error.Reason;
                        refusedRegion = error.Region;
                    }
                    else Assert.True(doc.RemoveRegion(A));
                    break;
                case Delete:
                    deleted = doc.GetRegion(A);
                    Assert.True(doc.DeleteRegion(A));
                    break;
                case Restore:
                    doc.RestoreRegion(deleted!);
                    Assert.Same(deleted, doc.GetRegion(A));
                    break;
                default:
                    throw new InvalidOperationException();
            }
        }
        var region = doc.GetRegion(A);
        var live = doc.FindMarker("gate");
        var index = source.FindMarker("gate");
        var actual = TileRowCodec.EncodeFrame(step, [
            new(1, TileFieldType.Bool, source.IsKnown(A) ? 1u : 0u),
            new(2, TileFieldType.Bool, source.IsLoaded(A) ? 1u : 0u),
            new(3, TileFieldType.Bool, region?.Dirty == true ? 1u : 0u, Present: region is not null),
            new(4, TileFieldType.I32, (uint)(live?.X ?? 0), Present: live is not null),
            new(5, TileFieldType.I32, (uint)(index?.X ?? 0), Present: index is not null),
            TileRow.String(6, TileFieldType.Utf8, doc.UnloadedRegionHashes.GetValueOrDefault(A)),
            new(7, TileFieldType.U32, (uint)reason.GetValueOrDefault(), Present: reason.HasValue),
            new(8, TileFieldType.I32, unchecked((uint)refusedRegion.GetValueOrDefault().Rx), Present: refusedRegion.HasValue),
            new(9, TileFieldType.I32, unchecked((uint)refusedRegion.GetValueOrDefault().Rz), Present: refusedRegion.HasValue),
        ]);
        var expected = TileRowCodec.EncodeFrame(step, TileOracleRunner.Evaluate(command));
        Assert.Null(TileRowCodec.FirstDifference(expected, actual));

        var entries = journal.Capture(TileReadScope.Full).Entries;
        if (region is null && source.IsKnown(A))
        {
            Assert.Equal(new[] { B, A }, doc.UnloadedRegionHashes.Keys);
            Assert.Equal(2, entries.Length);
            var reordered = Assert.Single(entries, row => row.Key == B);
            Assert.Equal((Clear, Replace, KHAOZ_WORLDSTORE_EDIT), (reordered.Resident, reordered.Source, reordered.Cause));
        }
        else Assert.Single(entries);
        var entry = Assert.Single(entries, row => row.Key == A);
        Assert.Equal(region is null ? Clear : Replace, entry.Resident);
        Assert.Equal(source.IsKnown(A) && region is null ? Replace : Clear, entry.Source);
        Assert.Equal(command.Payload.Contains(Move) || command.Payload.Contains(Delete)
            ? KHAOZ_WORLDSTORE_EDIT : KHAOZ_WORLDSTORE_RESIDENCY, entry.Cause);
        if (!publish) return actual;

        using var read = TileNativeMirror.Read(doc, null, TileReadScope.Full);
        var header = read.CopyManifestForTests();
        var membership = read.Admit(KHAOZ_TILES_MEMBERSHIP, A);
        bool loaded = membership.membership == (uint)KHAOZ_TILES_RESIDENT;
        int? x = loaded ? Assert.Single(read.CopyRegion(A).Markers).X : null;
        int? indexed = header.Markers.SingleOrDefault(m => m.Name == "gate")?.X;
        string? hash = header.Regions.SingleOrDefault(r => r.Rx == A.Rx && r.Rz == A.Rz)?.Hash;
        return TileRowCodec.EncodeFrame(step, [
            new(2, TileFieldType.Bool, loaded ? 1u : 0u),
            new(4, TileFieldType.I32, (uint)x.GetValueOrDefault(), Present: x.HasValue),
            new(5, TileFieldType.I32, (uint)indexed.GetValueOrDefault(), Present: indexed.HasValue),
            TileRow.String(6, TileFieldType.Utf8, hash),
        ]);
    }

    [Fact]
    public void FirstScopedCaptureLeavesUnverifiedOrderAndKnownOnlyFactsPending()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        source.EnsureLoaded(A);
        var doc = source.Document;
        Assert.Null(doc.TileTracking);
        var journal = doc.StartTileTracking();
        Assert.Empty(journal.Capture(OnlyA).Entries);
        var full = Capture(journal, doc, TileReadScope.Full);
        Assert.Equal(2, full.Entries.Length);
        var a = Assert.Single(full.Entries, row => row.Key == A);
        var b = Assert.Single(full.Entries, row => row.Key == B);
        Assert.Equal(Replace, a.Resident);
        Assert.Equal(Replace, b.Source);
        journal.Acknowledge(full.Image, [new(A, b.Serial), new(B, b.Serial)]);
        Assert.Equal(a, Assert.Single(journal.Capture(TileReadScope.Full).Entries));
        var copy = source.CopyIndex();
        copy.Known.Clear();
        copy.Markers["gate"].Tags![0] = "south";
        Assert.True(source.IsKnown(B));
        Assert.Equal("north", Assert.Single(source.FindMarker("gate")!.Tags!));
    }

    [Fact]
    public void AScopedSourceRemovalDoesNotTurnAShiftedIndexIntoAnEdit()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var journal = doc.StartTileTracking();
        Capture(journal, doc, TileReadScope.Full).Adopt();
        Assert.True(doc.DeleteRegion(A));
        var removed = Capture(journal, doc, new([A], Header: true));
        Assert.Equal(Clear, Assert.Single(removed.Entries).Source);
        removed.Adopt();
        Assert.Empty(journal.Capture(TileReadScope.Full).Entries);
        doc.UnloadedRegionHashes[B] = null!;
        Assert.Empty(journal.Capture(new([B])).Entries);
        var refreshed = Assert.Single(journal.Capture(TileReadScope.Full).Entries);
        Assert.Equal((B, Replace, KHAOZ_WORLDSTORE_EDIT), (refreshed.Key, refreshed.Source, refreshed.Cause));
    }

    [Fact]
    public void CleanDirectEditsReplacementAndOrderRequireTheirExactCoverage()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var journal = doc.StartTileTracking();
        var region = doc.GetOrCreateRegion(A);
        region.Planes[0].Heights = new(TileRegion.TileCount);
        region.Markers.Add(new() { Name = "gate", Tags = ["north"] });
        doc.AttachRegion(new(B, 1));
        var initial = Capture(journal, doc, TileReadScope.Full);
        Assert.Equal(KHAOZ_WORLDSTORE_EDIT, Assert.Single(initial.Entries, row => row.Key == A).Cause);
        Assert.Equal(KHAOZ_WORLDSTORE_RESIDENCY, Assert.Single(initial.Entries, row => row.Key == B).Cause);
        initial.Adopt();
        region.Dirty = false;
        region.Planes[0].Heights![0]++;
        Assert.Empty(journal.Capture(new([A], Layers: 1)).Entries);
        var changed = Capture(journal, doc, OnlyA);
        var edit = Assert.Single(changed.Entries);
        Assert.Equal(KHAOZ_WORLDSTORE_EDIT, edit.Cause);
        region.Markers[0].Tags![0] = "south";
        changed.Adopt();
        var nested = Capture(journal, doc, OnlyA);
        Assert.True(Assert.Single(nested.Entries).Serial > edit.Serial);
        nested.Adopt();
        Assert.Empty(journal.Capture(TileReadScope.Full).Entries);
        Assert.True(doc.DetachRegion(B));
        doc.AttachRegion(new(B, 1));
        var replacement = Capture(journal, doc, TileReadScope.Full);
        Assert.Equal(B, Assert.Single(replacement.Entries).Key);
        replacement.Adopt();
        // B stays resident while A rejoins behind both B and the new region.
        RegionCoord between = new(2, 0);
        Assert.True(doc.DetachRegion(A));
        doc.GetOrCreateRegion(between);
        doc.RestoreRegion(region);
        Assert.Equal(new[] { B, between, A }, doc.Regions.Keys);
        Assert.Empty(journal.Capture(OnlyA).Entries);
        var order = Capture(journal, doc, TileReadScope.Full);
        Assert.Equal(3, order.Entries.Length);
        Assert.Single(order.Entries, entry => entry.Key == B);
        Assert.All(order.Entries, entry => Assert.Equal(KHAOZ_WORLDSTORE_EDIT, entry.Cause));
        order.Adopt();
        Assert.Empty(journal.Capture(TileReadScope.Full).Entries);
        // A rejoins at the back again, keeping the relative order of the retained keys.
        Assert.True(doc.DetachRegion(A));
        Assert.True(doc.DetachRegion(between));
        doc.RestoreRegion(region);
        Assert.Equal(new[] { B, A }, doc.Regions.Keys);
        region.Planes[0].Heights![0]++;
        Assert.Empty(journal.Capture(OnlyA).Entries);
        var back = journal.Capture(TileReadScope.Full).Entries;
        Assert.Equal(2, back.Length);
        Assert.Equal(new[] { A, between }.ToHashSet(), back.Select(entry => entry.Key).ToHashSet());
    }

    [Fact]
    public void AnOrderChangeThatEveryRecordCallsResidencyIsAnEdit()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var saved = new TileWorldDocument { Id = "tracked", PlaneCount = 1 };
        RegionCoord between = new(2, 0);
        foreach (var key in (RegionCoord[])[A, B, between]) saved.GetOrCreateRegion(key);
        TileWorldFile.Save(saved, files.Directory);
        var source = TileWorldSource.Open(files.Directory);
        var doc = source.Document;
        Assert.NotNull(source.EnsureLoaded(A));
        Assert.NotNull(source.EnsureLoaded(B));
        var journal = doc.StartTileTracking();
        // Both loads still wait, so neither key gets an entry from the order. A comes back behind B.
        Assert.True(source.Unload(A));
        Assert.NotNull(source.EnsureLoaded(between));
        Assert.NotNull(source.EnsureLoaded(A));

        var moved = Capture(journal, doc, TileReadScope.Full);
        Assert.Equal(3, moved.Entries.Length);
        Assert.All(moved.Entries, entry => Assert.Equal(KHAOZ_WORLDSTORE_RESIDENCY, entry.Cause));
        Assert.Equal(KHAOZ_WORLDSTORE_EDIT, moved.Batch.OrderCause);
    }

    [Fact]
    public void UndoAfterAdoptedDeletionIsAnEditEvenForTheSameCleanObject()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var resident = source.EnsureLoaded(A)!;
        var journal = doc.StartTileTracking();
        Capture(journal, doc, TileReadScope.Full).Adopt();
        Assert.True(doc.DeleteRegion(A));
        var removed = Capture(journal, doc, TileReadScope.Full);
        Assert.Equal(Clear, Assert.Single(removed.Entries).Resident);
        removed.Adopt();
        doc.RestoreRegion(resident);
        Assert.False(resident.Dirty);
        var restored = Assert.Single(journal.Capture(TileReadScope.Full).Entries);
        Assert.Equal((A, Replace, KHAOZ_WORLDSTORE_EDIT), (restored.Key, restored.Resident, restored.Cause));
    }

    [Fact]
    public void FailedSaveAndDirtyRefusalPreserveTheUnadoptedEditThroughUnload()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var journal = doc.StartTileTracking();
        var region = source.EnsureLoaded(A)!;
        Capture(journal, doc, TileReadScope.Full).Adopt();
        var marker = doc.SetMarker("gate", 9, 2, 0);
        marker.X = TileRegion.Size;
        var changed = Assert.Single(journal.Capture(OnlyA).Entries);
        var failure = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, source.Directory));
        Assert.Equal(TileWorldRefusal.RegionMarkerOutsideBounds, failure.Reason);
        Assert.True(region.Dirty);
        Assert.Equal(TileWorldRefusal.RegionDirty, Assert.Throws<TileWorldException>(() => source.Unload(A)).Reason);
        Assert.Equal(changed, Assert.Single(journal.Capture(OnlyA).Entries));
        marker.X = 9;
        TileWorldFile.Save(doc, source.Directory);
        Assert.False(region.Dirty);
        var before = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        Assert.True(before.Matches(doc, null, TileReadScope.Full));
        var saved = Assert.Single(journal.Capture(OnlyA).Entries);
        Assert.True(saved.Serial > changed.Serial);
        Assert.True(source.Unload(A));
        Assert.Empty(journal.Capture(OnlyA).Entries);
        var pending = Capture(journal, doc, TileReadScope.Full);
        var unload = Assert.Single(pending.Entries);
        Assert.True(unload.Serial > saved.Serial);
        Assert.Equal(KHAOZ_WORLDSTORE_EDIT, unload.Cause);
        Assert.Equal((Clear, Replace), (unload.Resident, unload.Source));
        pending.Adopt();
        Assert.Empty(journal.Capture(TileReadScope.Full).Entries);
        Assert.NotNull(source.EnsureLoaded(A));
        Assert.True(before.Matches(doc, null, OnlyA));
        Assert.False(before.Matches(doc, null, TileReadScope.Full));
    }

    [NativeFact]
    public void KeyedAttachPublishesResidencyBeforeOrderIsAdopted()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var journal = doc.StartTileTracking();
        using var owner = Create(out var token);
        using var empty = Lease(token, out var start);
        doc.AttachRegion(new(A, 1));
        ulong serial = journal.PendingSerialForTests(A);
        var image = TileLiveImage.Capture(doc, null, OnlyA);
        var captured = journal.CaptureImage(image);
        TileJournalBatch[] unnamed =
        [
            captured with { Projections = default }, captured with { Projections = [] },
            captured with { Projections = [new(A, Keep, Keep, KHAOZ_WORLDSTORE_RESIDENCY)] },
        ];
        Assert.All(unnamed, batch =>
        {
            var missing = Assert.Throws<TileAdmissionException>(() => TilePatchWriter.Apply(token, image, batch, 0));
            Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, missing.Reason);
            Assert.Equal(A, missing.Region);
        });
        using (Lease(token, out var refused)) Assert.Equal(0UL, refused.generation);
        var scoped = TilePatchWriter.Apply(token, image, captured, 0);
        using var held = Lease(token, out var current);
        Assert.Equal(scoped.Info.generation, current.generation);
        var net = TileBridgeTests.Changes(start.lease, current.lease);
        var added = Assert.Single(net, change => change.key.kind == 1 && change.key.x == A.Rx && change.key.z == A.Rz);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_ADDED, (byte)KHAOZ_WORLDSTORE_RESIDENCY), (added.kind, added.cause));
        Assert.Equal((uint)KHAOZ_TILES_RESIDENT, Check(current.lease, Request(scoped, KHAOZ_TILES_MEMBERSHIP)).membership);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
            Check(current.lease, Request(scoped, KHAOZ_TILES_RESIDENTS))).Reason);
        Assert.Empty(scoped.Included);
        journal.Acknowledge(image, scoped.Included.AsSpan());
        Assert.Equal(serial, Assert.Single(journal.Capture(TileReadScope.Full).Entries).Serial);
    }

    [NativeFact]
    public void KeyedReloadRequiresHeaderAndRemovesTheAdoptedSourceWithResidencyCause()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var journal = doc.StartTileTracking();
        using var owner = Create(out var token);
        var original = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var initial = TilePatchWriter.Apply(token, original, journal.CaptureImage(original), 0);
        using var retained = Lease(token, out var old);
        Assert.Equal(initial.Info.generation, old.generation);
        journal.Acknowledge(original, initial.Included.AsSpan());
        Assert.NotNull(source.EnsureLoaded(A));
        var partial = TileLiveImage.Capture(doc, null, OnlyA);
        var withoutHeader = journal.CaptureImage(partial);
        using var fresh = Create(out var emptyToken);
        var missing = Assert.Throws<TileAdmissionException>(() => TilePatchWriter.Apply(emptyToken, partial, withoutHeader, 0));
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, missing.Reason);
        Assert.Equal(A, missing.Region);
        using var unchanged = Lease(emptyToken, out var rejected);
        Assert.Equal(0UL, rejected.generation);
        var refusal = Assert.Throws<TileAdmissionException>(() => TilePatchWriter.Apply(token, partial,
            withoutHeader with { Previous = initial }, old.generation));
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, refusal.Reason);
        Assert.Equal(A, refusal.Region);
        var scope = OnlyA with { Header = true };
        var image = TileLiveImage.Capture(doc, null, scope);
        var scoped = TilePatchWriter.Apply(token, image, journal.CaptureImage(image) with { Previous = initial }, old.generation);
        using var held = Lease(token, out var current);
        Assert.Equal(scoped.Info.generation, current.generation);
        var net = TileBridgeTests.Changes(old.lease, current.lease);
        var removed = Assert.Single(net, change => change.key.kind == 6 && change.key.x == A.Rx && change.key.z == A.Rz);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_REMOVED, (byte)KHAOZ_WORLDSTORE_RESIDENCY), (removed.kind, removed.cause));
        Assert.Equal((byte)KHAOZ_WORLDSTORE_RESIDENCY, Assert.Single(net, change => change.key.kind == 1).cause);
        Assert.Equal((uint)KHAOZ_TILES_UNLOADED, Check(old.lease, Request(initial, KHAOZ_TILES_MEMBERSHIP)).membership);
        Assert.Equal((uint)KHAOZ_TILES_RESIDENT, Check(current.lease, Request(scoped, KHAOZ_TILES_MEMBERSHIP)).membership);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
            Check(current.lease, Request(scoped, KHAOZ_TILES_RESIDENTS))).Reason);
        journal.Acknowledge(image, scoped.Included.AsSpan());
        var fullImage = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var repair = journal.CaptureImage(fullImage);
        Assert.Equal(A, Assert.Single(repair.Entries).Key);
        var full = TilePatchWriter.Apply(token, fullImage,
            repair with { Previous = scoped }, current.generation);
        using var latest = Lease(token, out var adopted);
        Assert.Equal(full.Info.generation, Check(adopted.lease, Request(full, KHAOZ_TILES_RESIDENTS)).generation);
        var ordered = Assert.Single(TileBridgeTests.Changes(current.lease, adopted.lease), change => change.key.kind == 3);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_RESIDENCY), (ordered.kind, ordered.cause));
        journal.Acknowledge(fullImage, full.Included.AsSpan());
        Assert.True(journal.SharesBaselineForTests(fullImage));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
    }

    [NativeFact]
    public void ResidentOrderCarriesTheJournalsNetCauseAcrossBatchesAndRetries()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var journal = doc.StartTileTracking();
        using var owner = Create(out var token);
        using var order = new OrderProbe(doc, journal, token);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_ADDED, (byte)KHAOZ_WORLDSTORE_EDIT), order.Publish());
        Assert.NotNull(source.EnsureLoaded(A));
        doc.GetOrCreateRegion(new(2, 0));
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_EDIT), order.Publish());
        doc.SetMarker("gate", 9, 2, 0);
        Assert.Null(order.Publish());
        Assert.NotNull(source.EnsureLoaded(B));
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_RESIDENCY), order.Publish());
        doc.Reorder([.. doc.Regions.Keys.Reverse()]);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_EDIT), order.Publish());
        Assert.True(source.Unload(B));
        var image = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var missing = Assert.Throws<TileAdmissionException>(() => TilePatchWriter.Apply(token, image,
            journal.CaptureImage(image) with { OrderCause = null, Previous = order.Commit }, order.Generation));
        Assert.Equal((KHAOZ_TILES_INCOMPLETE_SCOPE, null), (missing.Reason, missing.Region));
        using (Lease(token, out var unpublished)) Assert.Equal(order.Generation, unpublished.generation);
        Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_RESIDENCY), order.Publish());
    }

    [NativeFact]
    public void ReorderWhileALoadAwaitsFullCoveragePublishesTheOrderAsAnEditAndTheLoadAsResidency()
    {
        Check(OnlyA);
        Check(new([B], TileRegionRows.AllLayers, Objects: true, Markers: true, Header: true));

        static void Check(TileReadScope keyed)
        {
            using var files = new TileFormatParityTests.ManifestFile([]);
            var source = Open(files.Directory);
            var doc = source.Document;
            Assert.NotNull(source.EnsureLoaded(A));
            var journal = doc.StartTileTracking();
            using var owner = Create(out var token);
            using var order = new OrderProbe(doc, journal, token);
            order.Publish();
            Assert.NotNull(source.EnsureLoaded(B));
            Assert.Null(order.Publish(keyed));
            bool published = order.Changes.Any(change => change.key.kind == 1 && change.key.x == B.Rx);
            Assert.Equal(keyed.Keys.Contains(B), published);
            Assert.Equal([A, B], doc.Regions.Keys);
            // A rejoins at the end, leaving B and its pending load intact.
            var first = doc.GetRegion(A)!;
            Assert.True(doc.DetachRegion(A));
            doc.GetOrCreateRegion(new(2, 0));
            doc.RestoreRegion(first);
            Assert.Equal(new[] { B, new RegionCoord(2, 0), A }, doc.Regions.Keys);
            Assert.Equal(((byte)KHAOZ_WORLDSTORE_CHANGED, (byte)KHAOZ_WORLDSTORE_EDIT), order.Publish());
            if (published) return;
            var loaded = Assert.Single(order.Changes, change => change.key.kind == 1 && change.key.x == B.Rx);
            Assert.Equal(((byte)KHAOZ_WORLDSTORE_ADDED, (byte)KHAOZ_WORLDSTORE_RESIDENCY), (loaded.kind, loaded.cause));
        }
    }

    private sealed class OrderProbe : IDisposable
    {
        private readonly TileWorldDocument _doc;
        private readonly TileResidencyJournal _journal;
        private readonly ulong _token;
        private khaoz_worldstore_lease_info _before;
        private TileStoreHandle _held;

        internal OrderProbe(TileWorldDocument doc, TileResidencyJournal journal, ulong token)
        {
            (_doc, _journal, _token) = (doc, journal, token);
            _held = Lease(token, out _before);
        }

        internal TileCommit Commit { get; private set; }
        internal khaoz_worldstore_change[] Changes { get; private set; } = [];
        internal ulong Generation => _before.generation;

        internal (byte Kind, byte Cause)? Publish(TileReadScope? scope = null)
        {
            var image = TileLiveImage.Capture(_doc, null, scope ?? TileReadScope.Full);
            Commit = TilePatchWriter.Apply(_token, image, _journal.CaptureImage(image) with { Previous = Commit },
                _before.generation);
            _journal.Acknowledge(image, Commit.Included.AsSpan());
            var next = Lease(_token, out var after);
            Changes = TileBridgeTests.Changes(_before.lease, after.lease);
            var order = Changes.Where(change => change.key.kind == 3).ToArray();
            _held.Dispose();
            (_held, _before) = (next, after);
            return order.Length == 0 ? null : (Assert.Single(order).kind, order[0].cause);
        }

        public void Dispose() => _held.Dispose();
    }

    [NativeFact]
    public void FullAdoptionReleasesIndependentRowsAndOrderAfterScopedChanges()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var body = source.EnsureLoaded(A)!;
        var other = doc.GetOrCreateRegion(new(2, 0));
        other.Planes[0].Heights = new(TileRegion.TileCount);
        other.Planes[0].Heights![0] = 7;
        TileWorldFile.Save(doc, files.Directory);
        var journal = doc.StartTileTracking();
        Assert.True(journal.RetainedForTests.Observations > 0);
        using var mirror = doc.StartNativeMirror();
        using var first = TileNativeMirror.Read(doc, null, TileReadScope.Full);
        Assert.True(first.SharesBaselineForTests(journal));
        Assert.Equal((0, 0), journal.RetainedForTests);
        Assert.NotNull(source.EnsureLoaded(B));
        var refusal = Assert.Throws<TileAdmissionException>(() =>
        {
            using var unexpected = TileNativeMirror.Read(doc, null, OnlyA with { AllResidents = true, Keys = [] });
        });
        Assert.Equal((KHAOZ_TILES_INCOMPLETE_SCOPE, B), (refusal.Reason, refusal.Region));
        Assert.True(first.SharesBaselineForTests(journal));
        Assert.Equal((1, doc.Regions.Count), journal.RetainedForTests);
        using var retried = TileNativeMirror.Read(doc, null, TileReadScope.Full);
        Assert.NotEqual(0UL, retried.IncludedForTests(B));
        Assert.Equal(0UL, journal.PendingSerialForTests(B));
        Assert.True(retried.SharesBaselineForTests(journal));
        Assert.Equal((0, 0), journal.RetainedForTests);
        Assert.False(body.Dirty);
        body.Markers[0].Tags![0] = "east";
        using var scoped = TileNativeMirror.Read(doc, null, OnlyA);
        Assert.True(scoped.SharesBaselineForTests(journal));
        Assert.NotEqual(0UL, scoped.IncludedForTests(A));
        Assert.Equal(0UL, journal.PendingSerialForTests(A));
        other.Planes[0].Heights![0] = 19;
        Assert.False(other.Dirty);
        using var full = TileNativeMirror.Read(doc, null, TileReadScope.Full);
        Assert.True(full.SharesBaselineForTests(journal));
        Assert.NotEqual(0UL, full.IncludedForTests(other.Coord));
        Assert.Equal(0UL, full.IncludedForTests(A));
        Assert.Equal((0, 0), journal.RetainedForTests);
        Assert.Equal(first.Generation, first.Admit(KHAOZ_TILES_RESIDENTS).generation);
    }

    [NativeFact]
    public void IncompleteInventoryCannotAdoptResidentOrder()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(A);
        doc.UnloadedRegionHashes[B] = "AbC";
        var journal = doc.StartTileTracking();
        var bodies = OnlyA with { AllResidents = true, Keys = [] };
        using var owner = Create(out var token);
        var image = TileLiveImage.Capture(doc, null, bodies);
        var scoped = TilePatchWriter.Apply(token, image, journal.CaptureImage(image), 0);
        using var held = Lease(token, out var current);
        Assert.Equal(scoped.Info.generation, Check(current.lease, Request(scoped, KHAOZ_TILES_REGION)).generation);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
            Check(current.lease, Request(scoped, KHAOZ_TILES_RESIDENTS))).Reason);
        journal.Acknowledge(image, scoped.Included.AsSpan());
        var fullImage = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var batch = journal.CaptureImage(fullImage);
        Assert.Equal(2, batch.Entries.Length);
        var unnamed = Assert.Throws<TileAdmissionException>(() => TilePatchWriter.Apply(token, fullImage,
            batch with { Entries = batch.Entries.RemoveAll(row => row.Key == B), Previous = scoped }, current.generation));
        Assert.Equal((KHAOZ_TILES_INCOMPLETE_SCOPE, B), (unnamed.Reason, unnamed.Region));
        using (Lease(token, out var kept)) Assert.Equal(current.generation, kept.generation);
        var full = TilePatchWriter.Apply(token, fullImage,
            batch with { Previous = scoped }, current.generation);
        using var latest = Lease(token, out var adopted);
        Assert.Equal(full.Info.generation, Check(adopted.lease, Request(full, KHAOZ_TILES_RESIDENTS)).generation);
        journal.Acknowledge(fullImage, full.Included.AsSpan());
        Assert.Empty(journal.Capture(TileReadScope.Full).Entries);
    }

    [NativeFact]
    public void AdoptionKeepsOmittedDeletionAndSupersedingUnloadOnTheirOwnSerials()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var journal = doc.StartTileTracking();
        source.EnsureLoaded(A);
        using var owner = Create(out ulong token);
        var before = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var initial = TilePatchWriter.Apply(token, before, journal.CaptureImage(before), 0);
        using var retained = Lease(token, out var old);
        Assert.Equal(initial.Info.generation, old.generation);
        journal.Acknowledge(before, initial.Included.AsSpan());
        Assert.True(doc.DeleteRegion(B));
        doc.SetMarker("gate", 9, 2, 0, ["east"]);
        TileWorldFile.Save(doc, files.Directory);
        var image = TileLiveImage.Capture(doc, null, OnlyA);
        var batch = journal.CaptureImage(image);
        var edited = Assert.Single(batch.Entries);
        Assert.Equal(A, edited.Key);
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Assert.Throws<TileAdmissionException>(() =>
            TilePatchWriter.Apply(token, image, batch, 0)).Reason);
        Assert.True(journal.SharesBaselineForTests(before));
        Assert.Throws<InvalidOperationException>(() => TilePatchWriter.Apply(0, image, journal.CaptureImage(image), 0));
        Assert.True(journal.SharesBaselineForTests(before));
        var retry = journal.CaptureImage(image);
        Assert.Equal(edited, Assert.Single(retry.Entries));
        var scoped = TilePatchWriter.Apply(token, image, retry with { Previous = initial }, old.generation);
        using var held = Lease(token, out var current);
        Assert.Equal(scoped.Info.generation, current.generation);
        Assert.Equal(current.generation, Check(current.lease, Request(scoped, KHAOZ_TILES_REGION)).generation);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Assert.Throws<TileAdmissionException>(() =>
            Check(current.lease, Request(scoped, KHAOZ_TILES_RESIDENTS))).Reason);
        Assert.Equal(new TileJournalPair(A, edited.Serial), Assert.Single(scoped.Included));
        Assert.True(source.Unload(A));
        journal.Acknowledge(image, scoped.Included.AsSpan());
        var finalImage = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var outstanding = journal.CaptureImage(finalImage);
        Assert.Equal(2, outstanding.Entries.Length);
        var deletion = Assert.Single(outstanding.Entries, entry => entry.Key == B);
        Assert.Equal((Clear, KHAOZ_WORLDSTORE_EDIT), (deletion.Source, deletion.Cause));
        Assert.True(deletion.Serial < edited.Serial);
        var unload = Assert.Single(outstanding.Entries, entry => entry.Key == A);
        Assert.True(unload.Serial > edited.Serial);
        Assert.Equal(KHAOZ_WORLDSTORE_RESIDENCY, unload.Cause);
        var final = TilePatchWriter.Apply(token, finalImage, outstanding with { Previous = scoped }, current.generation);
        using var latest = Lease(token, out var adopted);
        Assert.Equal(final.Info.generation, adopted.generation);
        journal.Acknowledge(finalImage, final.Included.AsSpan());
        Assert.Empty(journal.Capture(TileReadScope.Full).Entries);
        var original = TileOriginalReader.CopyManifest(old.lease, initial.Info.lineage).Rows.Manifest;
        Assert.Equal(2, original.Markers.Count);
        Assert.Equal(B.Rx, Assert.Single(original.Regions).Rx);
        var manifest = TileOriginalReader.CopyManifest(adopted.lease, final.Info.lineage).Rows.Manifest;
        var marker = Assert.Single(manifest.Markers);
        Assert.Equal(9, marker.X);
        Assert.Equal("east", Assert.Single(marker.Tags!));
        Assert.Equal(source.CopyIndex().Known[A], Assert.Single(manifest.Regions).Hash);
        Assert.NotNull(source.EnsureLoaded(A));
        Assert.False(finalImage.Matches(doc, null, TileReadScope.Full));
        var reload = Assert.Single(journal.Capture(TileReadScope.Full).Entries);
        Assert.Equal((Replace, Clear, KHAOZ_WORLDSTORE_RESIDENCY), (reload.Resident, reload.Source, reload.Cause));
    }
}
