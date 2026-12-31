using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileNativeWorldCatalogTests
{
    [NativeFact]
    public async Task AQuestionKeepsItsCatalogWhenAnotherReaderSelectsADifferentOne()
    {
        var document = new TileWorldDocument();
        document.GetOrCreateRegion(default);
        document.AddObject("deck", 5, 5, 0, 0);
        var world = TileNativeWorld.Of(document);
        var first = WalkCatalog(1);
        var second = WalkCatalog(2);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var changed = new ManualResetEventSlim();
        var reader = Task.Factory.StartNew(() =>
        {
            try
            {
                var view = world.AcquireQueries(first);
                try
                {
                    held.SetResult();
                    changed.Wait();
                    return WalkHeight(view);
                }
                finally { view.Return(); }
            }
            catch (System.Exception error)
            {
                held.TrySetException(error);
                throw;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            await held.Task;
            var view = world.AcquireQueries(second);
            try { Assert.Equal(2f, WalkHeight(view)); }
            finally { view.Return(); }
        }
        finally
        {
            changed.Set();
            try { await reader; }
            finally { world.End(); }
        }
        Assert.Equal(1f, await reader);
    }

    [NativeFact]
    public void ALaterCatalogRefreshKeepsTheSampleWithItsOriginalIdentity()
    {
        var document = new TileWorldDocument();
        document.GetOrCreateRegion(default);
        document.AddObject("deck", 5, 5, 0, 0);
        var world = TileNativeWorld.Of(document);
        var original = WalkCatalog(1);
        var equivalent = WalkCatalog(1);
        try
        {
            var version = world.Ask(original);
            var observed = version.CatalogSelection;
            Assert.Same(original, observed.Catalogs);

            original.Archetype("deck")!.WalkSurfaces![0]!.Height = 2;
            long refreshedStamp = TileCatalogWrites.Count;
            Assert.Same(version, world.Ask(equivalent));
            Assert.Same(equivalent, version.CatalogSelection.Catalogs);
            Assert.Equal(refreshedStamp, version.CatalogSelection.Stamp);
            Assert.True(observed.Stamp < refreshedStamp);

            var view = world.AcquireQueries(original);
            try { Assert.Equal(2f, WalkHeight(view)); }
            finally { view.Return(); }
        }
        finally { world.End(); }
    }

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
            long oldSample = original.CatalogSelection.Stamp;
            other.Material(3)!.Name = "Unrelated edit";
            long sampled = TileCatalogWrites.Count;
            Assert.True(sampled > oldSample);

            Assert.Same(original, world.Ask(selected));
            Assert.Equal(sampled, original.CatalogSelection.Stamp);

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

    private static TileWorldCatalogs WalkCatalog(int height) => TileWorldCatalogs.LoadJson($$"""
        {"archetypes":[{"id":"deck","name":"Deck","meshRef":"deck.glb","walkSurfaces":[{"height":{{height}}}]}]}
        """, "decks");

    private static float WalkHeight(TileQueryView view)
    {
        var answer = TileLiveHeightQueries.Sample(view,
            KhaozEngine.Native.Interop.khaoz_tiles_height_kind.KHAOZ_TILES_HEIGHT_WALK, 5.5f, -5.5f, 0);
        Assert.Equal(1, answer.found);
        return answer.height_metres;
    }
}
