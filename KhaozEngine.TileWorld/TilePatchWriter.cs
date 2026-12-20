using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;

namespace KhaozEngine.TileWorld;

internal static unsafe class TilePatchWriter
{
    internal static TileCommit Apply(ulong document, in TileLiveImage image, in TileJournalBatch batch, ulong expectedBase)
    {
        if (image.Issue != TileLiveIssue.None)
            throw new ArgumentException("The image contains unrepresentable inputs.", nameof(image));
        var previous = batch.Previous;
        if (expectedBase != 0 && previous.Info.lineage == 0)
            throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
        if (previous.Info.lineage != 0 && (previous.Info.lineage != document || previous.Info.generation != expectedBase))
            throw new ArgumentException("The previous publication does not match the patch base.", nameof(batch));
        bool complete = previous.Info.selection == (uint)khaoz_tiles_selection.KHAOZ_TILES_COMPLETE;
        if (complete != (previous.Info.binding != 0) || complete != (previous.Selection is not null))
            throw new TileAdmissionException(KHAOZ_TILES_WRONG_BINDING);
        var entries = Validate(image, batch, out var included);
        var action = image.CatalogAction;
        var selection = action == TileBlockAction.Keep ? previous.Selection : image.Selection;
        if (action == TileBlockAction.Replace && selection!.SameSelection(previous.Selection))
            action = TileBlockAction.Keep;
        var catalog = action == TileBlockAction.Replace ? image.Catalog : default;
        int size = 0;
        foreach (var region in image.Regions)
            size = checked(size + region.Rows.Length + region.Canonical.Length);
        var bytes = new byte[size];
        var rows = new khaoz_tiles_patch_region[checked(image.Regions.Length + entries.Count)];
        fixed (byte* data = bytes, header = image.Header, selected = catalog)
        fixed (khaoz_tiles_patch_region* input = rows)
        {
            int count = 0, offset = 0;
            uint ordinal = 0;
            foreach (var region in image.Regions)
            {
                var key = region.Coord;
                entries.Remove(key, out var entry);
                ref var row = ref rows[count++];
                row = Delta(key, entry);
                if (!region.Present) continue;
                row.action = (byte)TileBlockAction.Replace;
                row.ordinal = ordinal++;
                row.rows = data + offset;
                row.row_bytes = (uint)region.Rows.Length;
                region.Rows.CopyTo(bytes.AsSpan(offset));
                offset += region.Rows.Length;
                if (!region.CanonicalValid) continue;
                row.canonical = data + offset;
                row.canonical_bytes = (uint)region.Canonical.Length;
                region.Canonical.CopyTo(bytes.AsSpan(offset));
                offset += region.Canonical.Length;
            }
            foreach (var (key, entry) in entries)
                rows[count++] = Delta(key, entry);

            var desc = new khaoz_tiles_patch_desc
            {
                byte_size = (uint)sizeof(khaoz_tiles_patch_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                lineage = document, expected_base = expectedBase, prior_binding = previous.Info.binding,
                tag = (byte)khaoz_tiles_patch_tag.KHAOZ_TILES_TRUSTED_LIVE,
                header = header, header_bytes = (uint)image.Header.Length,
                catalog_action = (byte)action, catalog_covered = (byte)(image.CatalogAction == TileBlockAction.Keep ? 0 : 1),
                catalog = selected, catalog_bytes = (uint)catalog.Length,
                all_residents = (byte)(image.AllResidents && !batch.HasOmissions ? 1 : 0),
                regions = input, region_count = (uint)count,
            };
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_apply_patch(document, &desc, &info, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
            return new(info, included, selection);
        }
    }

    private static khaoz_tiles_patch_region Delta(RegionCoord key, TileJournalEntry entry) => new()
    {
        rx = key.Rx, rz = key.Rz, cause = (byte)entry.Cause,
        action = (byte)entry.Resident, source_action = (byte)entry.Source,
    };

    private static Dictionary<RegionCoord, TileJournalEntry> Validate(TileLiveImage image, in TileJournalBatch batch,
        out ImmutableArray<TileJournalPair> included)
    {
        var selected = new Dictionary<RegionCoord, TileJournalEntry>();
        if (batch.Entries.IsDefaultOrEmpty)
        {
            included = [];
            return selected;
        }
        var pairs = ImmutableArray.CreateBuilder<TileJournalPair>(batch.Entries.Length);
        var covered = new Dictionary<RegionCoord, TileRegionImage>();
        foreach (var row in image.Regions) covered.Add(row.Coord, row);
        var known = new HashSet<RegionCoord>();
        if (!image.Header.IsEmpty)
            foreach (var row in TileManifestRows.Decode(image.Header).Manifest.Regions)
                known.Add(new(row.Rx, row.Rz));
        foreach (var entry in batch.Entries.AsSpan())
        {
            bool seen = covered.TryGetValue(entry.Key, out var region);
            bool resident = region?.Present == true;
            if (!selected.TryAdd(entry.Key, entry) || entry.Serial == 0 || !Enum.IsDefined(entry.Cause) ||
                entry.Resident > TileBlockAction.Replace || entry.Source > TileBlockAction.Replace ||
                (!seen && !image.AllResidents) ||
                (entry.Resident == TileBlockAction.Keep && entry.Source == TileBlockAction.Keep &&
                    (!resident || !image.AllResidents || image.Header.IsEmpty)) ||
                (entry.Resident == TileBlockAction.Replace && (!resident || !region!.Complete)) ||
                (entry.Resident == TileBlockAction.Clear && resident) ||
                (entry.Source != TileBlockAction.Keep && (image.Header.IsEmpty ||
                    known.Contains(entry.Key) != (entry.Source == TileBlockAction.Replace))))
                throw new ArgumentException("Journal entry does not match captured coverage.", nameof(batch));
            pairs.Add(new(entry.Key, entry.Serial));
        }
        included = pairs.MoveToImmutable();
        return selected;
    }
}
