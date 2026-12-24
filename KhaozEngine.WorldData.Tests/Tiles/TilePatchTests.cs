using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;

namespace KhaozEngine.Tests.WorldData;

public sealed unsafe class TilePatchTests
{
    internal static TileStoreHandle Create(out ulong token)
    {
        var desc = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong id;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_create_document(&desc, &id));
        token = id;
        return TileStoreHandle.AdoptDocument(id);
    }

    internal static TileStoreHandle Lease(ulong token, out khaoz_worldstore_lease_info info)
    {
        khaoz_worldstore_lease_info current;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(token, &current));
        info = current;
        return TileStoreHandle.AdoptLease(current.lease);
    }

    internal static khaoz_tiles_requirement Request(TileCommit commit, khaoz_tiles_operation operation) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        operation = (byte)operation, context = commit.Context,
    };

    internal static TileJournalBatch Standalone(TileLiveImage image, TileCommit previous = default,
        params TileJournalEntry[] entries)
    {
        var compared = ImmutableArray.CreateBuilder<TilePatchAction>();
        foreach (var row in image.Regions)
            if (!Array.Exists(entries, entry => entry.Key == row.Coord)) compared.Add(TilePatchAction.Compare(row));
        foreach (var key in image.Index.SourceKeys)
            if (image.Index.Region(key) is null && !Array.Exists(entries, entry => entry.Key == key))
                compared.Add(TilePatchAction.Compare(key));
        return new([.. entries], previous)
        {
            Projections = compared.ToImmutable(),
            OrderCause = image.AllResidents ? khaoz_worldstore_change_cause.KHAOZ_WORLDSTORE_EDIT : null,
        };
    }

    internal static khaoz_tiles_admission_result Check(ulong lease, khaoz_tiles_requirement request)
    {
        khaoz_tiles_admission_result result;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_check_admission(lease, &request, &result, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal(1, result.admitted);
        return result;
    }

    [Fact]
    public void ContractRowsMatchFrozenSnapshots()
    {
        var commands = PublicationOracle.Cases();
        Assert.Equal(15, commands.Length);
        Assert.All(commands, TileOracleTests.CheckFixture);
    }

    [NativeFact]
    public void EqualGenerationsAndEqualCatalogsDoNotSubstituteForRetainedOwner()
    {
        using var first = Create(out var token);
        using var second = Create(out var other);
        var doc = new TileWorldDocument();
        var a = new TileWorldCatalogs();
        var image = TileLiveImage.Capture(doc, a, TileReadScope.Full);
        TileCommit Publish(TileWorldCatalogs? selected, TileCommit previous, ulong expected)
        {
            var captured = TileLiveImage.Capture(doc, selected, TileReadScope.Full);
            return TilePatchWriter.Apply(token, captured, Standalone(captured, previous), expected);
        }
        var initial = TilePatchWriter.Apply(token, image, Standalone(image), 0);
        var swapped = TilePatchWriter.Apply(other, image, Standalone(image), 0);
        Assert.Equal(initial.Info.generation, swapped.Info.generation);
        Assert.NotEqual(0UL, initial.Info.lineage);
        Assert.NotEqual(token, initial.Info.lineage);
        Assert.NotEqual(swapped.Info.lineage, initial.Info.lineage);
        Assert.NotEqual(0UL, initial.Info.binding);
        using var held = Lease(token, out var old);
        var catalog = Request(initial, KHAOZ_TILES_CATALOG);
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Assert.Throws<TileAdmissionException>(() =>
            Check(old.lease, Request(swapped, KHAOZ_TILES_CATALOG))).Reason);
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Assert.Throws<TileAdmissionException>(() =>
            Publish(a, swapped, old.generation)).Reason);
        var unchanged = Publish(a, initial, old.generation);
        Assert.Equal(initial.Info.lineage, unchanged.Info.lineage);
        Assert.Equal(initial.Info.generation, unchanged.Info.generation);
        Assert.Equal(initial.Info.binding, unchanged.Info.binding);
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Assert.Throws<TileAdmissionException>(() =>
            TilePatchWriter.Apply(token, image, Standalone(image), old.generation)).Reason);
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Assert.Throws<TileAdmissionException>(() =>
            Publish(a, initial with { Selection = null }, old.generation)).Reason);
        using var retained = Lease(token, out var afterRefusal);
        Assert.Equal(old.generation, afterRefusal.generation);
        Assert.Equal(old.generation, Check(afterRefusal.lease, catalog).generation);
        var replacement = Publish(new(), unchanged, old.generation);
        Assert.NotEqual(initial.Info.binding, replacement.Info.binding);
        using var current = Lease(token, out var newer);
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Assert.Throws<TileAdmissionException>(() =>
            Check(newer.lease, catalog)).Reason);
        Assert.Equal(newer.generation, Check(newer.lease, Request(replacement, KHAOZ_TILES_CATALOG)).generation);
        var cleared = Publish(null, replacement, newer.generation);
        Assert.Equal(0UL, cleared.Info.binding);
        var restored = TilePatchWriter.Apply(token, image, Standalone(image, cleared), cleared.Info.generation);
        Assert.NotEqual(initial.Info.binding, restored.Info.binding);
        Assert.NotEqual(replacement.Info.binding, restored.Info.binding);
        first.Dispose();
        Assert.Equal(old.generation, Check(old.lease, catalog).generation);
    }

    [NativeFact]
    public void PartialHeightRefusalRetainsFieldAcrossShortRetryAndReleasesEvenWhenTranslationFails()
    {
        using var owner = Create(out var token);
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(default).Markers.Add(null!);
        var image = TileLiveImage.Capture(doc, null, new([default], Layers: 1, Plane: 0));
        var commit = TilePatchWriter.Apply(token, image, Standalone(image), 0);
        using var held = Lease(token, out var info);
        var req = Request(commit, KHAOZ_TILES_FIELDS);
        req.layers = 1;
        Assert.Equal(0, Check(info.lease, req).canonical_valid);
        req.layers = 2;
        khaoz_tiles_admission_result result;
        khaoz_tiles_refusal refusal;
        Assert.Equal((int)KHAOZ_OK, khaoz_tiles_check_admission(info.lease, &req, &result, &refusal));
        ulong detail = refusal.detail;
        uint required;
        try
        {
            Assert.Equal(0, result.admitted);
            Assert.NotEqual(0UL, detail);
            Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_tiles_read_refusal(detail, null, 0, &required));
            Assert.True(required > 12);
            byte[] buffer = new byte[required];
            Array.Fill(buffer, (byte)0xcd);
            fixed (byte* dst = buffer)
            {
                uint count;
                Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_tiles_read_refusal(detail, dst, required - 1, &count));
                Assert.Equal(required, count);
                Assert.All(buffer, b => Assert.Equal(0xcd, b));
                Assert.Equal((int)KHAOZ_OK, khaoz_tiles_read_refusal(detail, dst, required, &count));
                Assert.Equal(required, count);
                Assert.True(buffer.AsSpan(12).SequenceEqual("underlay"u8));
            }
        }
        catch
        {
            khaoz_tiles_release_refusal(detail);
            throw;
        }
        var error = Translate(refusal);
        Assert.Equal(KHAOZ_TILES_UNCOVERED_FIELD, error.Reason);
        Assert.Equal("underlay", error.Field);
        Assert.Equal(default(RegionCoord), error.Region);
        Assert.Equal(0, error.Plane);
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_read_refusal(detail, null, 0, &required));

        Assert.Equal((int)KHAOZ_OK, khaoz_tiles_check_admission(info.lease, &req, &result, &refusal));
        refusal.reason = uint.MaxValue;
        InvalidTranslation(refusal);
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_read_refusal(refusal.detail, null, 0, &required));

        static TileAdmissionException Translate(khaoz_tiles_refusal value) =>
            Assert.Throws<TileAdmissionException>(() => TileNativeRefusal.ThrowIfFailed(0, value));
        static void InvalidTranslation(khaoz_tiles_refusal value) =>
            Assert.Throws<InvalidOperationException>(() => TileNativeRefusal.ThrowIfFailed(0, value));
    }

    [NativeFact]
    public void SparseBatchValidatesEveryTransitionBeforeReturningItsExactPairs()
    {
        using var owner = Create(out var token);
        var doc = new TileWorldDocument();
        RegionCoord a = new(2, 0), b = new(4, 0), missing = new(5, 0);
        doc.GetOrCreateRegion(a);
        doc.GetOrCreateRegion(b);
        var image = TileLiveImage.Capture(doc, null, new([a, b], TileRegionRows.AllLayers, Objects: true, Markers: true));
        var first = new TileJournalEntry(a, 2, TileBlockAction.Replace);
        var last = new TileJournalEntry(b, 9, TileBlockAction.Replace);
        Assert.Throws<ArgumentException>(() => TilePatchWriter.Apply(token, image,
            new([first, last with { Key = missing }]), 0));
        Assert.Throws<ArgumentException>(() => TilePatchWriter.Apply(token, image, new([first, first]), 0));
        Assert.Throws<ArgumentException>(() => TilePatchWriter.Apply(token, image,
            new([first, last with { Resident = TileBlockAction.Clear }]), 0));
        var full = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        Assert.Throws<ArgumentException>(() => TilePatchWriter.Apply(token, full,
            Standalone(full, default, last with { Key = missing, Resident = TileBlockAction.Keep }), 0));
        var applied = TilePatchWriter.Apply(token, image, new([first, last]), 0);
        Assert.Equal(new TileJournalPair[] { new(a, 2), new(b, 9) }, applied.Included.ToArray());
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Assert.Throws<TileAdmissionException>(() =>
            TilePatchWriter.Apply(token, image, Standalone(image), 0)).Reason);
        using var held = Lease(token, out var info);
        Assert.Equal(applied.Info.generation, info.generation);
    }

    [NativeFact]
    public void ASharedAndARetainedRegionReachThePublication()
    {
        RegionCoord kept = new(0, 0), edited = new(1, 0);
        using var owner = Create(out var token);
        var doc = new TileWorldDocument { PlaneCount = 1 };
        foreach (var key in (RegionCoord[])[kept, edited])
            Array.Fill(doc.GetOrCreateRegion(key).Planes[0].Heights = new short[TileRegion.TileCount], (short)25);
        var image = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        var first = TilePatchWriter.Apply(token, image, Standalone(image), 0);

        var values = new short[TileRegion.TileCount];
        Array.Fill(values, (short)25);
        ulong layer;
        void* data;
        fixed (short* source = values)
            Assert.Equal((int)KHAOZ_OK, khaoz_tiles_layer_create(sizeof(short), (uint)values.Length, source, &layer, &data));
        values[7] = -40;
        ((short*)data)[7] = values[7];

        var plane = new khaoz_tiles_shared_plane { coverage = TileRegionRows.AllLayers, presence = 1 };
        plane.layers[0] = layer;
        var info = SendRetainedAndShared(token, first.Info, image.Header, kept, edited, &plane);
        Assert.Equal(first.Info.lineage, info.lineage);
        Assert.Equal(first.Info.generation + 1, info.generation);

        Assert.Equal((int)KHAOZ_OK, khaoz_tiles_layer_release(layer));
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_layer_release(layer));
        using var held = Lease(token, out var lease);
        khaoz_tiles_layer_counts counts;
        Assert.Equal((int)KHAOZ_OK, khaoz_tiles_layer_usage(&counts));
        Assert.True(counts.buffers >= 2 && counts.holders >= 2 && counts.bytes >= 2 * TileRegion.TileCount * sizeof(short));
        var (keptRows, editedRows) = (ReadRows(lease.lease, kept), ReadRows(lease.lease, edited));
        Assert.Equal((first.Info.generation, info.generation), (keptRows.Revision, editedRows.Revision));
        Assert.Equal((short)25, keptRows.Region.Planes[0].Heights![7]);
        Assert.Equal(values, editedRows.Region.Planes[0].Heights);
        Assert.Null(editedRows.Region.Planes[0].Underlay);
    }

    /// <summary>Sends a full patch that keeps one region and names the layers of the other by token.</summary>
    private static khaoz_tiles_publication_info SendRetainedAndShared(ulong token, khaoz_tiles_publication_info previous,
        ReadOnlySpan<byte> header, RegionCoord kept, RegionCoord edited, khaoz_tiles_shared_plane* plane)
    {
        using var data = new MemoryStream();
        using var writer = new TileManifestRows.Writer(data);
        writer.Write(0);
        writer.Int(1, edited.Rx); writer.Int(2, edited.Rz); writer.U64(3, 0); writer.Count(4, 1); writer.U8(5, plane->coverage);
        writer.Bool(12, true); writer.Count(13, 0); writer.Bool(23, true); writer.Count(24, 0);
        data.Position = 0;
        writer.Write(writer.Fields);
        fixed (byte* rows = data.ToArray(), headerRows = header)
        {
            var regions = stackalloc khaoz_tiles_patch_region[2];
            regions[0] = new() { rx = kept.Rx, rz = kept.Rz, action = (byte)KHAOZ_TILES_RETAIN };
            regions[1] = new()
            {
                rx = edited.Rx, rz = edited.Rz, action = (byte)KHAOZ_TILES_UPSERT, ordinal = 1,
                rows = rows, row_bytes = (uint)data.Length, planes = plane, plane_count = 1,
            };
            var desc = new khaoz_tiles_patch_desc
            {
                byte_size = (uint)sizeof(khaoz_tiles_patch_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                lineage = previous.lineage, expected_base = previous.generation, prior_binding = previous.binding,
                tag = (byte)khaoz_tiles_patch_tag.KHAOZ_TILES_SHARED_LIVE, all_residents = 1, has_order_cause = 1,
                catalog_covered = 1, header = headerRows, header_bytes = (uint)header.Length, regions = regions, region_count = 2,
            };
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal refusal;
            TileNativeRefusal.ThrowIfFailed(khaoz_tiles_apply_patch(token, &desc, &info, &refusal), refusal);
            return info;
        }
    }

    private static TileRegionRows ReadRows(ulong lease, RegionCoord key)
    {
        var coord = new khaoz_tiles_region_coord { rx = key.Rx, rz = key.Rz };
        khaoz_tiles_region_buffers buffers = default;
        khaoz_tiles_region_counts counts;
        khaoz_tiles_refusal refusal;
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_tiles_read_region(lease, coord, &buffers, &counts, &refusal));
        var rows = new byte[counts.rows_required];
        fixed (byte* destination = rows)
        {
            buffers = new() { rows = destination, row_capacity = (uint)rows.Length };
            Assert.Equal((int)KHAOZ_OK, khaoz_tiles_read_region(lease, coord, &buffers, &counts, &refusal));
        }
        return TileRegionRows.Decode(rows);
    }
}
