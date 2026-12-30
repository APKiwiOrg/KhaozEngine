using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Assets;

namespace KhaozEngine.MapDoc.Prefabs;

internal static class MapPrefabImplicitChildren
{
    internal static long Require(string prefab, MapAssetClosure assets, IReadOnlyList<MapPrefabChild> children,
        IReadOnlyList<MapPrefabLocalMaterialization> suppressed, long limit)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var leaves = new Dictionary<string, LeafCount>(StringComparer.Ordinal);
        var omitted = suppressed.Count == 0 ? null : suppressed
            .GroupBy(row => row.Placement.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(row => (row.Kind, row.ResourceId)).ToHashSet(),
                StringComparer.Ordinal);
        try
        {
            long total = 0;
            foreach (var placement in children.OfType<MapPrefabPlacementChild>())
            {
                if (placement.Value.AssetId is not { } id || assets.FindAsset(id) is not { } leaf) continue;
                if (!leaves.TryGetValue(id, out var work))
                {
                    work = CountLeaf(leaf);
                    leaves.Add(id, work);
                }
                long next = work.Total;
                if (omitted?.TryGetValue(placement.Key.Key, out var edges) is true)
                    foreach (var edge in edges)
                        if (work.Attachments.TryGetValue(edge, out long count)) next -= count;
                total = checked(total + next);
            }
            if (total > limit) throw Refusal(total);
            return total;
        }
        catch (OverflowException) { throw Refusal(long.MaxValue); }

        long SupportCount(string id)
        {
            if (counts.TryGetValue(id, out long count)) return count;
            if (!assets.HasSupport(id)) return 0;
            var surfaces = assets.BorrowSupport(id).Surfaces;
            count = surfaces.Refs.Count;
            foreach (var patch in surfaces.Patches.Values) count = checked(count + patch.Records.Count);
            counts.Add(id, count);
            return count;
        }

        LeafCount CountLeaf(MapResolvedAsset leaf)
        {
            var amounts = new Dictionary<(MapPrefabAttachmentKind, string), long>();
            long total = 0;
            foreach (string id in leaf.SupportResourceIds) Add(MapPrefabAttachmentKind.Support, id, SupportCount(id));
            foreach (string id in leaf.LightResourceIds) Add(MapPrefabAttachmentKind.Light, id, assets.HasLight(id) ? 1 : 0);
            return new(total, amounts);

            void Add(MapPrefabAttachmentKind kind, string id, long count)
            {
                total = checked(total + count);
                if (omitted is not null) amounts[(kind, id)] = checked(amounts.GetValueOrDefault((kind, id)) + count);
            }
        }

        MapDocumentException Refusal(long count) => new(MapDocumentRefusal.WorkCapacityExceeded,
            "Implicit prefab children exceed MaxChildren.")
        { AssetId = prefab, Operation = nameof(MapPrefabCapacity), Budget = "MaxChildren", FieldPath = "$.children", ActualCount = count, Limit = limit };
    }

    internal sealed class PlacedSum(long limit)
    {
        long _total;

        internal void Admit(string prefab, long count)
        {
            long total = count > long.MaxValue - _total ? long.MaxValue : _total + count;
            if (total > limit)
                throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded,
                    "The sum of implicit children across placed prefab instances exceeds MaxChildren.")
                {
                    AssetId = prefab, Operation = nameof(MapPrefabCapacity), Budget = "MaxChildren",
                    FieldPath = "$.prefabs.instances", ActualCount = total, Limit = limit,
                };
            _total = total;
        }
    }

    sealed record LeafCount(long Total, Dictionary<(MapPrefabAttachmentKind, string), long> Attachments);
}
