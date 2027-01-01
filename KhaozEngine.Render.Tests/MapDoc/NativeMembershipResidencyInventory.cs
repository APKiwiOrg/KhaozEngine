using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc.Interiors;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>Independent root model for windows with empty terrain, lights and foliage, and at most one roof.</summary>
internal static class NativeMembershipResidencyInventory
{
    /// <summary>One roof on each block of ground, because a window without a roof prepares no membership.</summary>
    internal static ResidencyFixture Roofed(bool farFootprint = false, params MapPlacement[] others)
    {
        using var native = MembershipAdmissionFixtures.Create(farFootprint);
        var closure = NativeRenderAssetFixtures.Presentation();
        var document = native.Document;
        MapPlacement[] roofs = farFootprint ? [Roof("roof", 1, 2), Roof("far-roof", 2, 200)] : [Roof("roof", 1, 2)];
        document.NativeAssets = closure.Roots.ToList();
        document.Placements = [.. roofs, .. others];
        document.NumericIdHighWaterMark = document.Placements.Count;
        document.BuildingIntent = new(1, [], [], [], [])
        { Roofs = roofs.Select(r => new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, r.Id)).ToArray() };
        return new(document, closure);

        static MapPlacement Roof(string id, long numeric, float x) =>
            new() { Id = id, AssetId = "roof", Kind = "invented", NumericId = numeric, X = x, Y = 1, Z = 2, Scale = 1 };
    }

    /// <summary>A window without a roof holds nothing for the rooms in it.</summary>
    internal static long Preparation(IReadOnlyList<MapRenderPlan> plans, int cellsUnderRoof = 0)
    {
        bool roof = cellsUnderRoof != 0;
        long bytes = roof ? MembershipAdmissionFixtures.Footprint(cellsUnderRoof) + MapMembershipCompactInventory.Cache : 0;
        foreach (var plan in plans)
        {
            Assert.Equal(roof ? ["roof"] : [], plan.Inventory.Placements.Inventory.Select(p => p.PlacementId));
            Assert.Empty(plan.Inventory.Foliage.GenerationKeys);
            long context = new MapAcquisitionInventoryOracle().Product(plan.FoliageContext.ProductForTests) + 512 + 256 + 64;
            // Plan control, three empty batches, the roof's batch with its pick rows or two more empty ones.
            bytes += new MapAcquisitionInventoryOracle().Scene(plan.Scene) + context + 1024 + 512 + 512 + 512 +
                (roof ? plan.Inventory.Placements.RetainedBytes + plan.PresentationGeometry.RetainedBytes : 1024 + 512);
            // The roof's index row, private membership and this window's Group control.
            if (roof) bytes += 128 + MembershipAdmissionFixtures.Private(roofs: 1, cells: cellsUnderRoof) + 512;
            bytes += 8L * plan.Inventory.Water.Cells.Count + 128L * plan.Resources.Count + MapRenderInventoryAudit.BindingBytes(plan);
            foreach (var water in plan.Resources.Select(r => r.Payload).OfType<MapWaterResource>())
            {
                bytes += 512L + ModelVertex.SizeInBytes * (long)water.BorrowMesh.Vertices.Length +
                    4L * water.BorrowMesh.Indices32.Length + water.BorrowClipData.Length;
            }
        }
        return bytes;
    }
}
