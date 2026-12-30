using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KhaozEngine.MapDoc.Prefabs;

internal readonly record struct MapPrefabCollectionUsage(long Instances, long Children, long Entries, long Overrides,
    long Transfers, long Attachments, long MaterializedAttachments, long Edges, long Patches, long Records, long Geometry)
{
    internal MapPrefabCollectionUsage Add(MapPrefabCollectionUsage other) =>
        new(Instances + other.Instances, Children + other.Children, Entries + other.Entries,
            Overrides + other.Overrides, Transfers + other.Transfers, Attachments + other.Attachments,
            MaterializedAttachments + other.MaterializedAttachments, Edges + other.Edges, Patches + other.Patches,
            Records + other.Records, Geometry + other.Geometry);

    internal MapPrefabCollectionUsage AddChildren(int count) =>
        this with { Children = Children + count, Geometry = Geometry + count };

    internal bool Fits(MapPrefabExpansionLimits limits) =>
        Instances <= limits.MaxInstances && Children <= limits.MaxChildren && Entries <= limits.MaxBindings &&
        Overrides <= limits.MaxOverrides && Transfers <= limits.MaxTransfers && Attachments <= limits.MaxTransfers &&
        MaterializedAttachments <= limits.MaxTransfers && Edges <= limits.MaxReferenceEdges &&
        Patches <= limits.MaxPatches && Records <= limits.MaxRecords && Geometry <= limits.MaxGeometryElements;
}

internal static class MapPrefabCollectionPreflight
{
    internal static MapPrefabCollectionUsage Read(JsonElement value, MapPrefabExpansionLimits limits)
    {
        long edges = 0, patches = 0, records = 0, geometry = 0;
        var totals = new Dictionary<string, long>(StringComparer.Ordinal);
        Visit(value, "", "$");
        return new(totals.GetValueOrDefault("instances"), totals.GetValueOrDefault("children"),
            totals.GetValueOrDefault("entries"), totals.GetValueOrDefault("overrides"),
            totals.GetValueOrDefault("transfers"), totals.GetValueOrDefault("attachments"),
            totals.GetValueOrDefault("materializedAttachments"), edges, patches, records, geometry);

        void Visit(JsonElement node, string name, string path, string parent = "")
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("width", out var width) && node.TryGetProperty("depth", out var depth))
                {
                    long x = width.GetInt32(), z = depth.GetInt32();
                    if (x is < 1 or > 64 || z is < 1 or > 64) throw new MapDocumentException(MapDocumentRefusal.BoundsInvalid, "Invalid prefab patch dimensions.")
                    { Width = (int)x, Depth = (int)z, FieldPath = path };
                    geometry += (x + 1) * (z + 1) + x * z;
                    MapPrefabCapacity.RequireGeometry(geometry, path, limits);
                }
                if (node.TryGetProperty("heightMode", out _) && node.TryGetProperty("supportBinding", out var markerBinding) &&
                    markerBinding.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty member in markerBinding.EnumerateObject())
                        if (member.Value.ValueKind == JsonValueKind.Null)
                            throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "Marker support binding member '" + member.Name + "' must not be null.")
                            { FieldPath = MapDocumentJsonPath.AppendProperty(MapDocumentJsonPath.AppendProperty(path, "supportBinding"), member.Name) };
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty p in node.EnumerateObject())
                {
                    if (!names.Add(p.Name)) throw new MapDocumentException(MapDocumentRefusal.SchemaMemberDuplicate, "Duplicate prefab member '" + p.Name + "'.") { FieldPath = path };
                    Visit(p.Value, p.Name, MapDocumentJsonPath.AppendProperty(path, p.Name), name);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                int count = node.GetArrayLength();
                if (name is "instances" or "children" or "entries" or "overrides" or "transfers" or "attachments" or "materializedAttachments")
                {
                    totals.TryGetValue(name, out long total);
                    totals[name] = total + count;
                    MapPrefabCapacity.RequireCollection(totals[name], name, path, true, limits);
                }
                MapPrefabCapacity.RequireCollection(count, name, path, false, limits);
                if (name == "references") edges += count;
                if (name == "patches") patches += count;
                if (name == "records") records += count;
                geometry += count;
                if (edges > limits.MaxReferenceEdges || patches > limits.MaxPatches || records > limits.MaxRecords || geometry > limits.MaxGeometryElements)
                    throw MapPrefabCapacity.AggregateRefusal(edges, patches, records, geometry, path, limits);
                int index = 0;
                foreach (JsonElement item in node.EnumerateArray()) Visit(item, name, $"{path}[{index++}]", parent);
            }
            else if (node.ValueKind == JsonValueKind.Null && !(parent == "supportBinding" && name is ("surfaceId" or "spaceId" or "referenceY" or "searchBelow" or "searchAbove")) &&
                (name == "parentSpace" && parent == "indoorSpan" || name is not ("numericId" or "parentSpace" or "owner" or "shadowExclusion" or "instanceId" or "previous" or "transform" or "assetId" or "tags" or
                "parent" or "aliasOf" or "sourcePatch" or "heightUnits" or "opening" or "surfaceId" or "bandTop" or "paintTargetSurfaceId" or "indoorSpan" or "anchor")))
                throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "Prefab member '" + name + "' must not be null.") { FieldPath = path };
        }
    }
}
