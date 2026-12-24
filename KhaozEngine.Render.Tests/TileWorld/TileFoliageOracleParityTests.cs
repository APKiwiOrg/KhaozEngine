using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Holds the frozen sample of the TileWorld trace, which the native kernels answer to, against the shipping one.</summary>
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
        Placed[] objects =
        [
            .. from placed in doc.AllObjects()
               let model = catalogs.Archetype(placed.ArchetypeId)
               where model is not null
               select new Placed(placed.X, placed.Z, placed.Rotation, placed.Plane, model.SizeX, model.SizeZ, (int)model.CollisionKind,
                   model.IsRoof, placed.Tags?.ToArray(), model.Tags?.ToArray()),
        ];
        int[] waters = [.. catalogs.Materials.Where(row => row.Value.Kind == GroundMaterialKind.Water).Select(row => (int)row.Key)];
        var frozenLayer = new Layer(0, 0f, -96f, 48f, 3, 3, density, [TileRenderTestData.Grass, TileRenderTestData.Water], true, true, 0.7f, 0.9f);
        var seen = new HashSet<TileFoliageRejection>();
        foreach (var point in Points())
        {
            float worldX = TileWorldSpace.WorldX(point.X, doc.TileSize), worldZ = TileWorldSpace.WorldZ(point.Y, doc.TileSize);
            var live = surface.SampleDetailed(worldX, worldZ);
            var frozen = SampleDetailed(new(Around(doc, waters, worldX, worldZ), frozenLayer, objects, smoothNormals), worldX, worldZ);
            Assert.Equal((point, Bits(live.Sample.Height), Bits(live.Sample.Normal), Bits(live.Sample.Density), (int)live.Reason, (int)live.VisibleMaterial),
                (point, Bits(frozen.Height), Bits(frozen.Normal), Bits(frozen.Density), (int)frozen.Reason, frozen.VisibleMaterial));
            seen.Add(live.Reason);
        }
        Assert.Equal(Enum.GetValues<TileFoliageRejection>(), seen.Order());
    }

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

    private static Ground Around(TileWorldDocument doc, int[] waters, float worldX, float worldZ)
    {
        const int side = 4;
        int west = (int)MathF.Floor(worldX / doc.TileSize) - 1, south = (int)MathF.Floor(-worldZ / doc.TileSize) - 1;
        return new(doc.TileSize, west, south, side, [.. Enumerable.Range(0, side * side).Select(i =>
        {
            int x = west + i % side, z = south + i / side;
            return new Tile(doc.GetRegion(RegionCoord.Of(x, z)) is not null, doc.GetUnderlay(x, z, 0), doc.GetOverlay(x, z, 0),
                (int)doc.GetOverlayShape(x, z, 0), doc.GetOverlayRotation(x, z, 0), (int)doc.GetSettings(x, z, 0), doc.CornerHeightCm(x, z, 0));
        })], waters);
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static (uint, uint, uint) Bits(Vector3 value) => (Bits(value.X), Bits(value.Y), Bits(value.Z));
}
