using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Foliage;

/// <summary>Indexes the authored rules inspected by scene generation capture.</summary>
internal sealed class MapFoliageCaptureRules
{
    readonly MapSceneScan _scan;
    readonly int _limit;
    readonly Dictionary<string, Dictionary<string, List<Match>>> _assets;
    internal int Checks { get; private set; }

    internal MapFoliageCaptureRules(MapFoliageSet foliage, MapSceneScan scan, int limit)
    {
        _scan = scan;
        _limit = limit;
        _assets = new(StringComparer.Ordinal);
        foreach (var layer in foliage.Layers)
            for (int i = 0; i < layer.ClearanceRules.Count; i++)
            {
                var rule = layer.ClearanceRules[i];
                if (!_assets.TryGetValue(rule.AssetId, out var byTag))
                    _assets.Add(rule.AssetId, byTag = new(StringComparer.OrdinalIgnoreCase));
                string tag = rule.PlacementTag ?? "";
                if (!byTag.TryGetValue(tag, out var rows)) byTag.Add(tag, rows = new());
                rows.Add(new(layer.Id, i, rule));
            }
    }

    internal Matches? For(MapPlacement placement)
    {
        if (placement.AssetId is not { } asset || !_assets.TryGetValue(asset, out var byTag)) return null;
        var tags = new HashSet<string>(placement.Tags, StringComparer.OrdinalIgnoreCase) { "" };
        int count = 0;
        foreach (string tag in tags)
            if (byTag.TryGetValue(tag, out var rows)) count = checked(count + rows.Count);
        if (CapacityDemandDiagnostics.Check(_scan, "MapFoliageCaptureRules.MaxFoliageRuleChecks.1", "MaxFoliageRuleChecks",
            Checks, count, _limit, count > _limit - Checks, CapacityDemandLifetime.Cumulative))
            throw new MapSceneCapacityException("MaxFoliageRuleChecks", (long)_limit + 1, _limit);
        Checks += count;
        if (count == 0) return null;

        var grouped = new Dictionary<string, List<Match>>(StringComparer.Ordinal);
        foreach (string tag in tags)
            if (byTag.TryGetValue(tag, out var rows))
                foreach (var row in rows)
                {
                    if (!grouped.TryGetValue(row.Layer, out var group)) grouped.Add(row.Layer, group = new());
                    group.Add(row);
                }
        foreach (var group in grouped.Values) group.Sort((a, b) => a.Order.CompareTo(b.Order));
        return new(grouped);
    }

    internal readonly record struct Match(string Layer, int Order, MapFoliageClearanceRule Rule);

    internal sealed class Matches(Dictionary<string, List<Match>> rows)
    {
        internal IEnumerable<MapFoliageClearanceRule> In(string layer) =>
            rows.TryGetValue(layer, out var matches) ? matches.Select(row => row.Rule) : [];
    }
}
