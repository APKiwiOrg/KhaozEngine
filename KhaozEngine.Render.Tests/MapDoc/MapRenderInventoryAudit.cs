using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.MapDoc;

internal static class MapRenderInventoryAudit
{
    internal static long ResidentBytes(MapRenderResidency residency, IEnumerable<MapRenderSourceState> sources,
        IEnumerable<MapRenderPlan> plans, long deviceBytes = 0) => Count(residency, sources, plans, [], deviceBytes).Total;

    internal static (long Total, long BuildingPlans) Count(MapRenderResidency residency, IEnumerable<MapRenderSourceState> sources,
        IEnumerable<MapRenderPlan> accepted, IEnumerable<MapRenderPlan> building, long deviceBytes = 0)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        long bytes = deviceBytes;
        foreach (var state in sources)
        {
            if (seen.Add(state.Source.Data)) bytes += state.Source.Data.CaptureWork.RetainedBytes;
            if (seen.Add(state.Extents)) bytes += state.Extents.MetadataBytes;
            if (seen.Add(state.Closure)) bytes += state.Closure.CapturedResources.Sum(resource => (long)resource.ByteLength);
        }
        foreach (var (identity, owned, closure) in residency.AssetCache.InventoryForTests)
        {
            if (seen.Add(identity)) bytes += owned;
            if (seen.Add(closure)) bytes += closure.CapturedResources.Sum(resource => (long)resource.ByteLength);
        }
        foreach (var plan in accepted.Concat(building))
        {
            if (seen.Add(plan.FoliageContext))
            {
                bytes += plan.FoliageContext.PreparationOwnership!.RootInventoryBytes(seen);
                bytes += MapFoliageRenderCache.For(plan.FoliageContext).RetainedBytes;
            }
        }
        int capacity = residency.RecordingCapacityForTests;
        if (capacity != 0) bytes += 512L + 512L * capacity;
        bytes += accepted.Sum(Plan);
        long pending = building.Sum(Plan);
        return (bytes + pending, pending);

        long Plan(MapRenderPlan plan)
        {
            long owned = plan.PreparationOwnership!.RootInventoryBytes(seen) + plan.Scene.PreparationOwnership!.RootInventoryBytes(seen);
            foreach (var cell in plan.Inventory.Water.Cells)
                if (seen.Add(cell)) owned += MapScopedWaterResult.CellInventoryBytes(cell);
            return owned + BindingBytes(plan);
        }
    }

    internal static long BindingBytes(MapRenderPlan plan)
    {
        if (plan.BindingRowsForTests is not { } rows) return 0;
        long bytes = 1024 + 128L * rows.Count;
        foreach (var resource in rows)
            if (resource.Payload is MapFoliageResource foliage)
                bytes += foliage.Models.Sum(model => 192L + 64L * model.Parts.Count);
        return bytes;
    }
}
