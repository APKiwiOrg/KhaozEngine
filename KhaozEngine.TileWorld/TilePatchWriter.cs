using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;

namespace KhaozEngine.TileWorld;

internal static unsafe class TilePatchWriter
{
    /// <summary>Publishes an image. The basis is the image of the expected base, and what still is the same object there stays as it is.</summary>
    internal static TileCommit Apply(ulong document, in TileLiveImage image, in TileJournalBatch batch, ulong expectedBase,
        TileLiveImage? basis = null, TileMirrorGates? gates = null)
    {
        if (image.Issue != TileLiveIssue.None)
            throw new ArgumentException("The image contains unrepresentable inputs.", nameof(image));
        var previous = batch.Previous;
        if (expectedBase != 0 && previous.Info.lineage == 0)
            throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
        if (previous.Info.lineage != 0 && previous.Info.generation != expectedBase)
            throw new ArgumentException("The previous publication does not match the patch base.", nameof(batch));
        bool complete = previous.Info.selection == (uint)khaoz_tiles_selection.KHAOZ_TILES_COMPLETE;
        if (complete != (previous.Info.binding != 0) || complete != (previous.Selection is not null))
            throw new TileAdmissionException(KHAOZ_TILES_WRONG_BINDING);
        var entries = Validate(image, batch, basis, out var included);
        var action = image.CatalogAction;
        var selection = action == TileBlockAction.Keep ? previous.Selection : image.Selection;
        if (action == TileBlockAction.Replace && selection!.SameSelection(previous.Selection))
            action = TileBlockAction.Keep;
        var catalog = action == TileBlockAction.Replace ? image.Catalog : default;
        var rows = new khaoz_tiles_patch_region[entries.Count];
        var parts = new List<byte[]>();
        var planes = new List<khaoz_tiles_shared_plane>();
        int count = 0, size = 0;
        uint ordinal = 0;
        foreach (var region in image.Regions)
        {
            entries.Remove(region.Coord, out var entry);
            ref var row = ref rows[count++];
            row = Delta(entry);
            if (region.Frozen is not { } frozen) continue;
            row.ordinal = ordinal++;
            if (entry.Resident == TileBlockAction.Retain) continue;
            row.row_bytes = Add(frozen.Encode(layers: false));
            row.canonical_bytes = Add(region.WriteCanonical());
            row.plane_count = (uint)frozen.LayerCoverage.Length;
            for (int i = 0; i < frozen.LayerCoverage.Length; i++)
                planes.Add(TokensOf(frozen.Region.Planes[i], frozen.LayerCoverage[i]));
        }
        foreach (var entry in entries.Values)
            rows[count++] = Delta(entry);
        var bodies = new byte[size];
        size = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(bodies, size);
            size += part.Length;
        }
        fixed (byte* data = bodies, header = image.Header, selected = catalog)
        fixed (khaoz_tiles_shared_plane* table = CollectionsMarshal.AsSpan(planes))
        fixed (khaoz_tiles_patch_region* input = rows)
        {
            byte* body = data;
            var plane = table;
            foreach (ref var row in rows.AsSpan())
            {
                if (row.row_bytes == 0) continue;
                row.rows = body;
                body += row.row_bytes;
                if (row.canonical_bytes != 0) row.canonical = body;
                body += row.canonical_bytes;
                row.planes = plane;
                plane += row.plane_count;
            }
            var desc = new khaoz_tiles_patch_desc
            {
                byte_size = (uint)sizeof(khaoz_tiles_patch_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                lineage = previous.Info.lineage, expected_base = expectedBase, prior_binding = previous.Info.binding,
                tag = (byte)khaoz_tiles_patch_tag.KHAOZ_TILES_SHARED_LIVE,
                header = header, header_bytes = (uint)image.Header.Length,
                catalog_action = (byte)action, catalog_covered = (byte)(image.CatalogAction == TileBlockAction.Keep ? 0 : 1),
                catalog = selected, catalog_bytes = (uint)catalog.Length,
                all_residents = (byte)(batch.OrderCause.HasValue ? 1 : 0),
                has_order_cause = (byte)(batch.OrderCause.HasValue ? 1 : 0),
                order_cause = (byte)batch.OrderCause.GetValueOrDefault(),
                regions = input, region_count = (uint)count,
            };
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal refusal;
            gates?.BeforePatch(desc);
            int status = khaoz_tiles_apply_patch(document, &desc, &info, &refusal);
            // The patch names buffers that only the image holds.
            GC.KeepAlive(image);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
            return new(info, included, selection);
        }

        uint Add(byte[] bytes)
        {
            parts.Add(bytes);
            size = checked(size + bytes.Length);
            return (uint)bytes.Length;
        }
    }

    /// <summary>One plane by the tokens of its layers. Their buffers carry the mark since the capture.</summary>
    private static khaoz_tiles_shared_plane TokensOf(TilePlaneData plane, byte coverage)
    {
        var row = new khaoz_tiles_shared_plane { coverage = coverage };
        Put(0, plane.Heights);
        Put(1, plane.Underlay);
        Put(2, plane.Overlay);
        Put(3, plane.OverlayShape);
        Put(4, plane.OverlayRotation);
        Put(5, plane.Settings);
        return row;

        void Put<T>(int slot, TileLayer<T>? layer) where T : unmanaged, IEquatable<T>
        {
            if (layer is null) return;
            row.layers[slot] = layer.Lend().Token;
            row.presence |= (byte)(1 << slot);
        }
    }

    private static khaoz_tiles_patch_region Delta(TilePatchAction entry) => new()
    {
        rx = entry.Key.Rx, rz = entry.Key.Rz, cause = (byte)entry.Cause,
        action = (byte)entry.Resident, source_action = (byte)entry.Source,
    };

    private static Dictionary<RegionCoord, TilePatchAction> Validate(TileLiveImage image, in TileJournalBatch batch,
        TileLiveImage? basis, out ImmutableArray<TileJournalPair> included)
    {
        // A batch that publishes resident order carries the order cause. Native has no default for it.
        if (batch.OrderCause is not { } order)
        {
            if (image.AllResidents && !batch.HasOmissions) throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE);
        }
        else if (!image.AllResidents || batch.HasOmissions || !Enum.IsDefined(order))
            throw new ArgumentException("Order cause does not match captured coverage.", nameof(batch));
        // Only a full patch on a full publication can leave a region out.
        var kept = batch.OrderCause.HasValue && basis is { Full: true } ? basis.Index : TileLiveIndex.Empty;
        var selected = new Dictionary<RegionCoord, TilePatchAction>();
        var pairs = ImmutableArray.CreateBuilder<TileJournalPair>(batch.Entries.AsSpan().Length);
        foreach (var entry in batch.Entries.AsSpan())
        {
            if (entry.Serial == 0) throw new ArgumentException("Missing journal serial.", nameof(batch));
            Select(entry.Action, acknowledge: true);
            pairs.Add(new(entry.Key, entry.Serial));
        }
        foreach (var action in batch.Projections.AsSpan()) Select(action, acknowledge: false);
        // The batch names every row and listed source. Native would publish an unnamed one as an edit.
        foreach (var row in image.Regions)
            if (!selected.TryGetValue(row.Coord, out var named) ||
                (row.Present && named.Resident is not (TileBlockAction.Replace or TileBlockAction.Retain)))
                throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE) { Region = row.Coord };
        foreach (var key in image.Index.SourceKeys)
            if (!selected.ContainsKey(key))
                throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE) { Region = key };
        included = pairs.MoveToImmutable();
        return selected;

        void Select(TilePatchAction entry, bool acknowledge)
        {
            var region = image.Index.Region(entry.Key);
            bool known = image.Index.TryGetSource(entry.Key, out _);
            bool resident = region?.Present == true;
            if (entry.Source != TileBlockAction.Keep && !image.HasHeader)
                throw new TileAdmissionException(KHAOZ_TILES_INCOMPLETE_SCOPE) { Region = entry.Key };
            if (!selected.TryAdd(entry.Key, entry) || !Enum.IsDefined(entry.Cause) ||
                entry.Resident > TileBlockAction.Replace || entry.Source > TileBlockAction.Replace ||
                (region is null && !image.AllResidents && (acknowledge || !known)) ||
                (acknowledge && entry.Resident == TileBlockAction.Keep && entry.Source == TileBlockAction.Keep) ||
                (entry.Resident == TileBlockAction.Replace && (!resident || (acknowledge && !region!.Complete))) ||
                (entry.Resident == TileBlockAction.Clear && resident) ||
                (entry.Source != TileBlockAction.Keep &&
                    known != (entry.Source == TileBlockAction.Replace)))
                throw new ArgumentException("Journal entry does not match captured coverage.", nameof(batch));
            // A region with a journal entry goes in full, even when it holds what it held before.
            if (!acknowledge && entry is { Resident: TileBlockAction.Replace, Source: TileBlockAction.Keep } &&
                region == kept.Region(entry.Key))
                selected[entry.Key] = entry with { Resident = TileBlockAction.Retain };
        }
    }
}
