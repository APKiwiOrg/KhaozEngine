using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileNativeWorldCatalogTests
{
    [NativeFact]
    public void MergingCatalogsWithoutASetterStillChangesTheSelection()
    {
        var first = TileWorldCatalogs.LoadJson("""
            {"materials":[{"id":1,"name":"Soil","color":"#556644"}]}
            """, "first");
        var other = LoadOther();
        var world = TileNativeWorld.Of(new TileWorldDocument());
        try
        {
            var shown = world.Publish(first);
            using var earlier = shown.Hold();
            _ = world.Ask(first);
            long beforeMerge = TileCatalogWrites.Count;
            var merged = TileWorldCatalogs.Merge(first, other);
            Assert.Equal(beforeMerge, TileCatalogWrites.Count);

            var selected = world.Publish(merged);
            Assert.NotEqual(shown.Binding, selected.Binding);
            Assert.Equal(merged.Materials.Keys.Order(), Catalog(selected).Materials.Select(row => row.Key).Order());
            var returned = world.Publish(first);
            Assert.NotEqual(selected.Binding, returned.Binding);
            Assert.Equal(first.Materials.Keys.Order(), Catalog(returned).Materials.Select(row => row.Key).Order());
            Assert.Equal(first.Materials.Keys.Order(), Catalog(in earlier).Materials.Select(row => row.Key).Order());
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData("box")]
    [InlineData("steep")]
    public void EqualComparisonAfterAnUnrelatedWriteRemembersItsSampleAndStillSeesNestedEdits(string entry)
    {
        var selected = LoadSelection();
        var other = LoadOther();
        var world = TileNativeWorld.Of(new TileWorldDocument());
        try
        {
            var original = world.Publish(selected);
            using var held = original.Hold();
            Assert.Same(original, world.Ask(selected));
            long oldSample = original.CatalogsAt;
            other.Material(3)!.Name = "Unrelated edit";
            long sampled = TileCatalogWrites.Count;
            Assert.True(sampled > oldSample);

            Assert.Same(original, world.Ask(selected));
            Assert.Equal(sampled, original.CatalogsAt);

            if (entry == "box")
                selected.Archetype("crate")!.CollisionBoxes![0].MaxY = 1.5f;
            else
                selected.Material(1)!.Steep!.FromDegrees = 45f;
            var edited = world.Ask(selected);
            Assert.NotEqual(original.Binding, edited.Binding);
            Assert.Same(original, world.Shown);
            Assert.Equal(entry == "box" ? 1f : 40f, Value(Catalog(in held)));
            Assert.Equal(entry == "box" ? 1.5f : 45f, Value(Catalog(edited)));
            Assert.Same(edited, world.Ask(selected));
        }
        finally { world.End(); }

        float Value(TileCatalogRows rows) => entry == "box"
            ? Assert.Single(rows.Archetypes).Value.CollisionBoxes![0].MaxY
            : Assert.Single(rows.Materials, row => row.Key == 1).Value.Steep!.FromDegrees!.Value;
    }

    private static TileWorldCatalogs LoadSelection() => TileWorldCatalogs.LoadJson("""
        {
            "materials": [
                {"id":1,"name":"Soil","color":"#556644","steep":{"material":2,"fromDegrees":40,"toDegrees":60}},
                {"id":2,"name":"Rock","color":"#777777"}
            ],
            "archetypes": [
                {"id":"crate","name":"Crate","meshRef":"crate.glb","collisionKind":"Solid",
                 "collisionBoxes":[{"minX":0,"maxX":1,"minY":0,"maxY":1,"minZ":0,"maxZ":1}]}
            ]
        }
        """, "selected");

    private static TileWorldCatalogs LoadOther() => TileWorldCatalogs.LoadJson("""
        {"materials":[{"id":3,"name":"Other","color":"#552255"}]}
        """, "other");
}
