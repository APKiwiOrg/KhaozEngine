using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Collection("NativeDeviceLifecycle")]
[Trait("Issue", "1649")]
public sealed class NativeMapResidentInventoryTests
{
    [Fact]
    public void OverlappingContent_PublishesAtItsIndependentlyCountedPeak()
    {
        using var fixture = CombinedFixture();
        var state = State(fixture, Window(-3, 3), Window(-2, 4));
        var scheduler = new ResidencyScheduler();
        var budgets = new MapRenderBudgets();
        long peak = 0;
        long settled;
        MapDrawSet expected;
        using (var unlimited = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, budgets, scheduler))
        {
            unlimited.ObserveBuildChargeForTests = (live, held) =>
            {
                Assert.InRange(live, 0, held);
                peak = Math.Max(peak, unlimited.Lifetime.CpuBytes - held + live);
            };
            ResidencyFixture.Complete(unlimited, scheduler);
            settled = MapRenderInventoryAudit.ResidentBytes(unlimited, [state], unlimited.AcceptedPlans);
            peak = Math.Max(peak, settled);
            expected = ResidencyFixture.Draw(unlimited);
        }
        using (var exact = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, budgets with { MaxResidentCpuBytes = peak }, scheduler))
        {
            ResidencyFixture.Complete(exact, scheduler);
            Assert.Equal(settled, exact.Lifetime.CpuBytes);
            Assert.Equal(expected.Draws, ResidencyFixture.Draw(exact).Draws);
            Assert.Equal(expected.Resources.Select(r => (r.Reference, r.PayloadDigest)),
                ResidencyFixture.Draw(exact).Resources.Select(r => (r.Reference, r.PayloadDigest)));
        }
        using var shortByOne = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 },
            budgets with { MaxResidentCpuBytes = peak - 1 }, scheduler);
        scheduler.RunAll();
        for (int i = 0; i < 16 && shortByOne.CurrentTransition.Status == MapSceneStatus.Incomplete; i++)
            shortByOne.Update();
        Assert.Equal(MapSceneStatus.CapacityExceeded, shortByOne.CurrentTransition.Status);
        var refusal = Assert.IsType<MapSceneCapacity>(shortByOne.CurrentTransition.Capacity);
        Assert.Equal(nameof(MapRenderBudgets.MaxResidentCpuBytes), refusal.LimitName);
        Assert.Equal(peak, refusal.Requested);
        Assert.Equal(peak - 1, refusal.Allowance);
        Assert.Null(shortByOne.CurrentTransition.AcceptedWitness);
        Assert.Equal(0, shortByOne.Lifetime.CpuBytes);
    }

    [Fact]
    public void OverlappingContent_AccountsForSharedInventoryAcrossColdAndWarmBuilds()
    {
        using var fixture = CombinedFixture();
        var a = Window(-3, 3); var b = Window(-2, 4); var c = Window(-4, 5);
        var state = State(fixture, a, b, c);
        var scheduler = new ResidencyScheduler();
        var device = new ResidencyDevice { UploadCpuBytes = 0 };
        using var residency = new MapRenderResidency(state, device, null, scheduler);
        var boundaries = new List<int>();
        residency.ObserveBuildInventoryForTests = (plans, retained, final) =>
        {
            var expected = MapRenderInventoryAudit.Count(residency, [state], residency.AcceptedPlans, plans);
            Assert.Equal(expected.BuildingPlans, retained);
            Assert.Equal(expected.Total, residency.Lifetime.CpuBytes);
            boundaries.Add(final ? -plans.Count : plans.Count);
        };
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(new[] { 1, 2, -3 }, boundaries);
        Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
        var initial = ResidencyFixture.Draw(residency);
        Assert.Contains(initial.Resources, resource => resource.Reference.Key.Kind == MapRenderKind.Water);
        Assert.Contains(initial.Resources, resource => resource.Reference.Key.Kind == MapRenderKind.Roof);
        Assert.Contains(initial.Resources, resource => resource.Reference.Key.Kind == MapRenderKind.Placement);
        Assert.All(residency.AcceptedPlans, plan =>
        {
            Assert.NotEmpty(plan.Inventory.Terrain.CanonicalFaces);
            Assert.NotEmpty(plan.Inventory.Foliage.GeneratedIdentities);
        });
        Assert.Contains(residency.AcceptedPlans, plan => plan.RoofEvaluation?.Counts.FootprintCacheHits > 0);

        var contexts = residency.AcceptedPlans.Select(plan => plan.FoliageContext).ToArray();
        boundaries.Clear();
        residency.SetWindows([a with { DrawBounds = a.DrawBounds with { MinY = -501 } },
            b with { DrawBounds = b.DrawBounds with { MinY = -501 } }, c]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(new[] { 1, -2 }, boundaries);
        Assert.NotSame(contexts[0], residency.AcceptedPlans[0].FoliageContext);
        Assert.NotSame(contexts[1], residency.AcceptedPlans[1].FoliageContext);
        Assert.Same(contexts[2], residency.AcceptedPlans[2].FoliageContext);
        Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
        Assert.Equal(initial.Resources.Select(r => (r.Reference.Key, r.PayloadDigest)),
            ResidencyFixture.Draw(residency).Resources.Select(r => (r.Reference.Key, r.PayloadDigest)));
    }

    internal static MapSceneScope Window(float minimum, float maximum)
    {
        var scope = ResidencyFixture.Window(minimum, maximum);
        return scope with
        {
            Channels = MapSceneChannels.All,
            DrawBounds = scope.DrawBounds with { MinZ = -18 },
            Surfaces = scope.Surfaces with { LocalMin = new(minimum, -18) }
        };
    }

    internal static MapRenderSourceState State(ResidencyFixture fixture, params MapSceneScope[] windows)
    {
        var state = fixture.FoliageState();
        return state with
        {
            Windows = windows,
            Policy = ResidencyFixture.Policy(foliage: state.Policy.Foliage,
                terrain: new Dictionary<ushort, string> { [1] = "paint", [10] = "paint" })
        };
    }

    internal static ResidencyFixture CombinedFixture()
    {
        var fixture = ResidencyFixture.Foliage();
        using var water = NativeSceneFixtures.Create("water-negative");
        var doc = fixture.Document;
        doc.Water = water.Document.Water;
        var body = doc.Water!.Bodies[0];
        doc.Water.Bodies[0] = body with { Domain = body.Domain with { Rects = [new(-2, -16, 0, -14)] } };
        doc.Surfaces.Refs.AddRange(water.Document.Surfaces.Refs);
        foreach (var patch in water.Document.Surfaces.Patches) doc.Surfaces.Patches.Add(patch.Key, patch.Value);
        var floor = doc.Surfaces.Patches[new("wet-floor", -1, -1)];
        floor.CellMinZ = 48;
        int room = floor.Records.FindIndex(record => record is MapSpaceDoc);
        var around = new MapRecordRef("around", floor.Key);
        floor.Records[room] = ((MapSpaceDoc)floor.Records[room]) with { Kind = MapSpaceKind.Room, Parent = around };
        floor.Records.AddRange([new MapSpaceDoc(around.Id, MapSpaceKind.Exterior, null, null, [], [], [], []),
            new MapPrismDomain("wet-ring", 1, new("wet-space", floor.Key), around, "", "wet-storey", new(MapLatticeFrame.ImportedMetreCentimetre, [new(-2, -16, 0, -14)], []), -1, 3)]);
        int footprint = floor.Records.FindIndex(record => record is MapSpaceFootprint);
        floor.Records[footprint] = ((MapSpaceFootprint)floor.Records[footprint]) with
        { SlotCells = [48 * 64 + 62, 48 * 64 + 63, 49 * 64 + 62, 49 * 64 + 63] };
        int surface = doc.Surfaces.Refs.FindIndex(reference => reference.Id == "wet-floor");
        var wetFloor = doc.Surfaces.Refs[surface];
        doc.Surfaces.Refs[surface] = wetFloor with
        {
            SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(wetFloor,
                [KeyValuePair.Create(floor.Key, MapSurfaceSemantics.PatchDigest(floor))])
        };
        doc.Placements.Add(new MapPlacement { Id = "roof", AssetId = "A", Kind = "cosmetic", NumericId = 1, X = -1, Y = 2, Z = -15 });
        doc.Placements.Add(new MapPlacement { Id = "prop", AssetId = "B", Kind = "cosmetic", NumericId = 2, X = 1, Y = 0, Z = 1 });
        doc.NumericIdHighWaterMark = 2;
        doc.BuildingIntent = new(1, [new("roof-room", World(MapPrefabChildKind.Placement, "roof"),
            [World(MapPrefabChildKind.Record, "wet-space")], [], 3)], [], [], [])
        {
            Roofs = [World(MapPrefabChildKind.Placement, "roof")], Storeys = [new(1, "wet-storey", "Wet", null)],
        };
        return fixture;

        static MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
    }
}
