using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Terrain;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverBatchOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Holds the frozen sample and batch of the TileWorld trace, which the native side answers to, against the shipping ones.</summary>
public sealed class TileFoliageOracleParityTests
{
    private const int Shaped = 40, Shapes = 5, Turns = 4;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FrozenSampleGivesTheBitsOfTheShippingSurface(bool smoothNormals)
    {
        var doc = TileRenderTestData.GreyboxWorld();
        var catalogs = TileRenderTestData.Catalogs;
        Author(doc);
        byte[] density = [255, 255, 0, 255, 200, 255, 90, 255, 255];
        var layer = new TileFoliageLayer("grass", 0, 0f, -96f, 48f, 3, 3, density, 3, 0.5f, 0.8f, 1.2f, -0.04f,
            [new TileFoliageArchetype("bush", 1f)], [TileRenderTestData.Grass, TileRenderTestData.Water], true, true, 0.7f, 0.9f);
        var surface = new TileFoliageSurface(doc, catalogs, layer, smoothNormals);
        var objects = Objects(doc, catalogs);
        var waters = Waters(catalogs);
        var frozenLayer = new Layer(0, 0f, -96f, 48f, 3, 3, density, [TileRenderTestData.Grass, TileRenderTestData.Water], true, true, 0.7f, 0.9f);
        var seen = new HashSet<TileFoliageRejection>();
        foreach (var point in Points())
        {
            float worldX = TileWorldSpace.WorldX(point.X, doc.TileSize), worldZ = TileWorldSpace.WorldZ(point.Y, doc.TileSize);
            var live = surface.SampleDetailed(worldX, worldZ);
            const int side = 4;
            int west = (int)MathF.Floor(worldX / doc.TileSize) - 1, south = (int)MathF.Floor(-worldZ / doc.TileSize) - 1;
            var frozen = SampleDetailed(new(Around(doc, waters, west, south, side, 0), frozenLayer, objects, smoothNormals), worldX, worldZ);
            Assert.Equal((point, Bits(live.Sample.Height), Bits(live.Sample.Normal), Bits(live.Sample.Density), (int)live.Reason, (int)live.VisibleMaterial),
                (point, Bits(frozen.Height), Bits(frozen.Normal), Bits(frozen.Density), (int)frozen.Reason, frozen.VisibleMaterial));
            seen.Add(live.Reason);
        }
        Assert.Equal(Enum.GetValues<TileFoliageRejection>(), seen.Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FrozenBatchGivesTheBitsOfBothShippingBuilds(bool smoothNormals)
    {
        var (doc, catalogs) = TileCoverTestWorld.Create();
        Assert.True(Compare(doc, catalogs, TileCoverTestWorld.Region, smoothNormals));

        // The plant stands on the tile before its region, so the solid beside it lies outside the captured window.
        var (edge, edgeCatalogs) = (new TileWorldDocument { TileSize = 1.2f }, TileRenderTestData.Catalogs);
        foreach (int rx in new[] { 14, 15 })
            foreach (var plane in edge.GetOrCreateRegion(new(rx, 0)).Planes)
                plane.Underlay = [.. Enumerable.Repeat(TileRenderTestData.Grass, TileRegion.TileCount)];
        edge.AddObject("tree", 958, 43, 0, 0);
        edge.SetFoliageLayer(new("grass", 0, 1152f, -53f, 4f, 2, 2, [255, 255, 255, 255], 5519, 4.8f, 1f, 1f, 0f, [new("bush", 1f)], edgeFade: 2.4f));
        Assert.False(Compare(edge, edgeCatalogs, new(15, 0), smoothNormals));
    }

    /// <summary>Whether the direct and the captured build have the same rows, after each is compared with its frozen one.</summary>
    private static bool Compare(TileWorldDocument doc, TileWorldCatalogs catalogs, RegionCoord region, bool smoothNormals)
    {
        var objects = Objects(doc, catalogs);
        Layer[] layers = [.. doc.FoliageLayers.Select(Values)];
        var direct = Rows(TileCoverBuildInput.Generate(doc, catalogs, region, smoothNormals, doc.FoliageLayers));
        var captured = Rows(TileCoverBuildInput.Capture(doc, catalogs, region, smoothNormals, new(doc, catalogs)).Build());
        Assert.NotEmpty(captured);
        Assert.Equal(direct, Frozen(objects));
        Assert.Equal(captured, Frozen(Captured(objects, region.OriginX, region.OriginZ, layers, doc.TileSize)));
        return direct.SequenceEqual(captured);

        string[] Frozen(Placed[] kept) => Rows(doc.FoliageLayers.Zip(layers).SelectMany(pair =>
        {
            var (live, layer) = pair;
            var ground = Around(doc, Waters(catalogs), region.OriginX - Margin, region.OriginZ - Margin, RegionSide + 2 * Margin, layer.Plane);
            float[] weights = [.. live.Archetypes.Select(model => model.Weight)];
            var planting = new Planting(live.Seed, live.Spacing, live.ScaleMin, live.ScaleMax, live.RootOffset, weights);
            return Grow(new(ground, layer, kept, smoothNormals), planting, AreaOf(region.OriginX, region.OriginZ, doc.TileSize))
                .Select(plant => new GroundCoverInstance(live.Archetypes[plant.Model].Id, plant.Position, Transform(plant), plant.Rank));
        }));
    }

    private static Layer Values(TileFoliageLayer layer) => new(layer.Plane, layer.OriginX, layer.OriginZ, layer.CellSize, layer.Width, layer.Height,
        layer.CopyDensity(), [.. layer.AllowedUnderlays], layer.ExcludeIndoors, layer.ExcludeSolidObjects, layer.DoorClearance, layer.EdgeFade);

    private static string[] Rows(IEnumerable<GroundCoverInstance> instances) => [.. instances.Select(row => string.Join(' ',
        [row.ModelId, .. new[] { row.Position.X, row.Position.Y, row.Position.Z, row.ThinningRank }
            .Concat(Enumerable.Range(0, 16).Select(i => row.Transform[i / 4, i % 4])).Select(value => Bits(value).ToString("x8", null))]))];

    private static Placed[] Objects(TileWorldDocument doc, TileWorldCatalogs catalogs) =>
    [
        .. from placed in doc.AllObjects()
           let model = catalogs.Archetype(placed.ArchetypeId)
           where model is not null
           select new Placed(placed.X, placed.Z, placed.Rotation, placed.Plane, model.SizeX, model.SizeZ, (int)model.CollisionKind,
               model.IsRoof, placed.Tags?.ToArray(), model.Tags?.ToArray()),
    ];

    private static int[] Waters(TileWorldCatalogs catalogs) =>
        [.. catalogs.Materials.Where(row => row.Value.Kind == GroundMaterialKind.Water).Select(row => (int)row.Key)];

    private static void Author(TileWorldDocument doc)
    {
        doc.TileSize = 1.2f;
        for (int turn = 0; turn < Turns; turn++)
            for (int shape = 0; shape < Shapes; shape++)
            {
                int x = Shaped + 2 * shape, z = Shaped + 2 * turn;
                doc.SetCornerHeightCm(x + 1, z, 0, 30);
                doc.SetCornerHeightCm(x, z + 1, 0, -30);
                doc.SetCornerHeightCm(x + 1, z + 1, 0, (short)(60 + turn % 2));
                doc.SetOverlay(x, z, 0, TileRenderTestData.Road);
                doc.SetOverlayShape(x, z, 0, (TileOverlayShape)shape);
                doc.SetOverlayRotation(x, z, 0, turn);
            }
        doc.SetUnderlay(2, 2, 0, 0);
        doc.SetUnderlay(4, 2, 0, TileRenderTestData.Road);
        doc.SetUnderlay(6, 2, 0, TileRenderTestData.Water);
        doc.SetSettings(8, 2, 0, TileSettings.Indoors);
        doc.AddObject("tree", 10, 2, 0, 0);
        doc.AddObject("roof_flat", 14, 2, 1, 0);
        doc.AddObject("bush", 20, 2, 0, 1, ["Door"]);
    }

    /// <summary>East and north in tiles.</summary>
    private static IEnumerable<Vector2> Points()
    {
        foreach (float x in new[] { 1.25f, 2.5f, 3f, 4.5f, 6.5f, 8.5f, 10.5f, 14.5f, 16.5f, 20.5f, 21.4f, 24.5f, 63.9f, 70.5f, 95f })
            yield return new(x, 2.5f);
        yield return new(20.75f, 21.5f);
        yield return new(-0.5f, 2.5f);
        for (int tile = 0; tile < Shapes * Turns; tile++)
        {
            var corner = new Vector2(Shaped + 2 * (tile % Shapes), Shaped + 2 * (tile / Shapes));
            for (int i = 0; i < 9; i++) yield return corner + new Vector2(0.15f + 0.35f * (i % 3), 0.2f + 0.3f * (i / 3));
            yield return corner + new Vector2(1.25f, 0.5f);
        }
    }

    private static Ground Around(TileWorldDocument doc, int[] waters, int west, int south, int side, int plane) =>
        new(doc.TileSize, west, south, side, [.. Enumerable.Range(0, side * side).Select(i =>
        {
            int x = west + i % side, z = south + i / side;
            return new Tile(doc.GetRegion(RegionCoord.Of(x, z)) is not null, doc.GetUnderlay(x, z, plane), doc.GetOverlay(x, z, plane),
                (int)doc.GetOverlayShape(x, z, plane), doc.GetOverlayRotation(x, z, plane), (int)doc.GetSettings(x, z, plane),
                doc.CornerHeightCm(x, z, plane));
        })], waters);

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static (uint, uint, uint) Bits(Vector3 value) => (Bits(value.X), Bits(value.Y), Bits(value.Z));
}
