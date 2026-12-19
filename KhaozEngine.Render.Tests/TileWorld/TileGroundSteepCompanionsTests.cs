using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>How a catalog's steep companions reach the ground material set: a companion id becomes the slot that
/// id occupies, an omitted band becomes the catalog defaults, and the set refuses a companion on, or naming, its
/// reserved missing-material slot. Headless.</summary>
public class TileGroundSteepCompanionsTests
{
    static TileWorldCatalogs Catalog(string materials) =>
        TileWorldCatalogs.LoadJson($$"""{ "materials": [ {{materials}} ] }""", "memory");

    static TileGroundLayerImage Flat(TileGroundSteepLayer? steep = null) =>
        new() { AlbedoRgba = new byte[4], Steep = steep };

    [Fact]
    public void A_companion_id_becomes_the_slot_that_id_occupies()
    {
        // Material ids are out of slot order because the set sorts them.
        TileGroundMaterialSet set = TileGroundMaterials.Build(Catalog("""
            { "id": 14, "name": "rock", "color": "#7a7a7a" },
            { "id": 1, "name": "grass", "color": "#4d8a3a", "steep": { "material": 14, "fromDegrees": 35, "toDegrees": 65 } },
            { "id": 2, "name": "dirt", "color": "#8a6a3a" }
            """));

        TileGroundSteepLayer steep = set.Layers[set.SlotOf(1)].Steep!;
        Assert.Equal(set.SlotOf(14), steep.CompanionSlot);
        Assert.Equal(2, steep.CompanionSlot);
        Assert.Equal(35f, steep.FromDegrees);
        Assert.Equal(65f, steep.ToDegrees);
        Assert.Null(set.Layers[set.SlotOf(2)].Steep);
        Assert.Null(set.Layers[set.SlotOf(14)].Steep);
        Assert.Null(set.Layers[set.MissingSlot].Steep);
    }

    [NativeFact]
    public void An_adjacent_degree_companion_packs_distinct_portable_cosines()
    {
        const float fromDegrees = 35.018035888671875f, toDegrees = 35.01803970336914f;
        TileWorldCatalogs catalogs = Catalog(FormattableString.Invariant($$"""
            { "id": 14, "name": "rock", "color": "#7a7a7a" },
            { "id": 1, "name": "grass", "color": "#4d8a3a", "steep": {
                "material": 14, "fromDegrees": {{fromDegrees:R}}, "toDegrees": {{toDegrees:R}} } }
            """));
        TileGroundMaterialSet set = TileGroundMaterials.Build(catalogs);

        TileGroundSteepLayer steep = Assert.IsType<TileGroundSteepLayer>(set.Layers[set.SlotOf(1)].Steep);
        Vector4 band = TileGroundSteepShading.SteepBand(steep);
        Assert.Equal(BitConverter.SingleToUInt32Bits(PortableMath.Cos(toDegrees * (MathF.PI / 180f))),
            BitConverter.SingleToUInt32Bits(band.Y));
        Assert.Equal(BitConverter.SingleToUInt32Bits(PortableMath.Cos(fromDegrees * (MathF.PI / 180f))),
            BitConverter.SingleToUInt32Bits(band.Z));
    }

    [Fact]
    public void An_omitted_band_reaches_the_layer_as_the_catalog_defaults()
    {
        TileGroundMaterialSet set = TileGroundMaterials.Build(Catalog("""
            { "id": 1, "name": "grass", "color": "#4d8a3a", "steep": { "material": 3 } },
            { "id": 3, "name": "stone", "color": "#7a7a7a" }
            """));

        TileGroundSteepLayer steep = set.Layers[set.SlotOf(1)].Steep!;
        Assert.Equal(GroundMaterialSteep.DefaultFromDegrees, steep.FromDegrees);
        Assert.Equal(GroundMaterialSteep.DefaultToDegrees, steep.ToDegrees);
    }

    [Fact]
    public void A_chain_maps_one_hop_per_material()
    {
        TileGroundMaterialSet set = TileGroundMaterials.Build(Catalog("""
            { "id": 1, "name": "grass", "color": "#4d8a3a", "steep": { "material": 2 } },
            { "id": 2, "name": "dirt", "color": "#8a6a3a", "steep": { "material": 3 } },
            { "id": 3, "name": "stone", "color": "#7a7a7a" }
            """));

        Assert.Equal(set.SlotOf(2), set.Layers[set.SlotOf(1)].Steep!.CompanionSlot);
        Assert.Equal(set.SlotOf(3), set.Layers[set.SlotOf(2)].Steep!.CompanionSlot);
    }

    [Fact]
    public void A_companion_edited_wrong_after_load_is_refused_before_it_can_land_in_the_missing_slot()
    {
        TileWorldCatalogs catalogs = Catalog("""
            { "id": 3, "name": "stone", "color": "#7a7a7a", "steep": { "material": 1 } },
            { "id": 1, "name": "grass", "color": "#4d8a3a", "steep": { "material": 3 } }
            """);
        TileGroundMaterials.Build(catalogs);
        // Both become invalid, with the higher id inserted first. Refusal must still name the lowest id.
        catalogs.Material(3)!.Steep!.Material = 8;
        catalogs.Material(1)!.Steep!.Material = 9;

        var ex = Assert.Throws<TileWorldException>(() => TileGroundMaterials.Build(catalogs));
        Assert.Equal(TileWorldRefusal.SteepCompanionMissing, ex.Reason);
        Assert.Equal("ground material set", ex.SourceName);
        Assert.Equal((ushort)1, ex.MaterialId);
        Assert.Equal("grass", ex.MaterialName);
        Assert.Equal((ushort)9, ex.CompanionMaterialId);
    }

    [Fact]
    public void A_hand_built_set_refuses_a_companion_on_the_missing_slot()
    {
        var layers = new[] { Flat(), Flat(new TileGroundSteepLayer { CompanionSlot = 0, FromDegrees = 40f, ToDegrees = 55f }) };
        var ex = Assert.Throws<TileGroundMaterialSetArgumentException>(() => new TileGroundMaterialSet(1, 1, new ushort[] { 1 }, layers));
        Assert.Equal(TileGroundMaterialSetRefusal.MissingLayerHasCompanion, ex.Reason);
        Assert.Equal(1, ex.LayerIndex);
        Assert.Equal("layers", ex.ParamName);
    }

    [Theory]
    [InlineData(2, 40f, 55f)] // companion names the reserved missing slot
    [InlineData(1, 60f, 40f)] // band runs backwards
    public void A_hand_built_set_refuses_an_invalid_companion_or_band(
        int companionSlot, float fromDegrees, float toDegrees)
    {
        var layers = new[]
        {
            Flat(new TileGroundSteepLayer
            {
                CompanionSlot = companionSlot, FromDegrees = fromDegrees, ToDegrees = toDegrees,
            }),
            Flat(),
            Flat(),
        };
        if (companionSlot == 2)
        {
            var ex = Assert.Throws<TileGroundMaterialSetArgumentException>(() =>
                new TileGroundMaterialSet(1, 1, new ushort[] { 1, 2 }, layers));
            Assert.Equal(TileGroundMaterialSetRefusal.CompanionIsMissingLayer, ex.Reason);
            Assert.Equal("layers", ex.ParamName);
            Assert.Equal(0, ex.LayerIndex);
            Assert.Equal(companionSlot, ex.CompanionSlot);
            Assert.Equal(2, ex.MaterialSlotCount);
        }
        else
        {
            var ex = Assert.Throws<TileGroundSteepArgumentException>(() =>
                new TileGroundMaterialSet(1, 1, new ushort[] { 1, 2 }, layers));
            Assert.Equal(TileGroundSteepRefusal.BandOutsideRightAngle, ex.Reason);
            Assert.Equal("layers", ex.ParamName);
            Assert.Equal(0, ex.LayerIndex);
            Assert.Equal(fromDegrees, ex.FromDegrees);
            Assert.Equal(toDegrees, ex.ToDegrees);
        }
    }

    [Fact]
    public void A_sound_hand_built_set_packs_its_companion()
    {
        var layers = new List<TileGroundLayerImage>
        {
            Flat(new TileGroundSteepLayer { CompanionSlot = 1, FromDegrees = 40f, ToDegrees = 55f }),
            Flat(),
            Flat(),
        };
        var set = new TileGroundMaterialSet(1, 1, new ushort[] { 1, 2 }, layers);

        Vector4[] tail = TileGroundMaterialConfig.BuildParams(set.Layers, 0.15f);
        Assert.Equal(2f, tail[TileGroundMaterialConfig.SteepBandIndex].X);
        Assert.Equal(Vector4.Zero, tail[TileGroundMaterialConfig.SteepBandIndex + set.MissingSlot]);
    }
}
