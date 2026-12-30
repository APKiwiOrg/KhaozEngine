using System;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

/// <summary>Headless command tests for cosmetic foliage layers. They pin replacement, removal, undo and redo,
/// dirty coverage for arbitrary tile sizes, and the stronger rule that foliage edits never change collision.</summary>
public class FoliageCommandTests
{
    static TileFoliageLayer Layer(string id = "meadow", int plane = 0, float originX = -2.5f,
        float originZ = -7.5f, byte[]? density = null) => new(
        id, plane, originX, originZ, 0.5f, 3, 2, density ?? new byte[] { 0, 64, 128, 192, 224, 255 },
        seed: 7, spacing: 0.3f, scaleMin: 0.8f, scaleMax: 1.2f, rootOffset: -0.04f,
        archetypes: new[] { new TileFoliageArchetype("grass-a", 2f) }, allowedUnderlays: new ushort[] { 1, 2 });

    static TileEditingDocument Editing(out TileWorldDocument doc)
    {
        doc = TileWorldTestData.FlatWorld();
        doc.TileSize = 2.5f;
        return new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
    }

    [Fact]
    public void Set_replaces_and_undo_restores_the_whole_immutable_layer()
    {
        TileEditingDocument editing = Editing(out TileWorldDocument doc);
        TileFoliageLayer first = Layer(density: new byte[] { 1, 2, 3, 4, 5, 6 });
        doc.SetFoliageLayer(first);
        TileCollisionFlags before = editing.Collision.Get(0, 0, 0);
        TileFoliageLayer replacement = Layer(density: new byte[] { 6, 5, 4, 3, 2, 1 });

        var command = new SetFoliageLayerCommand(doc, replacement);
        editing.Execute(command);

        Assert.Equal("Set foliage layer", command.Label);
        Assert.Same(replacement, doc.GetFoliageLayer("meadow"));
        Assert.Single(command.DirtyRects);
        Assert.Equal(new TileDirtyRect(new TileRect(-1, 2, 1, 2), 0), command.DirtyRects.Single());
        Assert.Equal(before, editing.Collision.Get(0, 0, 0));

        Assert.True(editing.Undo());
        Assert.Same(first, doc.GetFoliageLayer("meadow"));
        Assert.Equal(before, editing.Collision.Get(0, 0, 0));
        Assert.True(editing.Redo());
        Assert.Same(replacement, doc.GetFoliageLayer("meadow"));
    }

    [Fact]
    public void Set_of_a_new_layer_undoes_to_absent()
    {
        TileEditingDocument editing = Editing(out TileWorldDocument doc);

        editing.Execute(new SetFoliageLayerCommand(doc, Layer()));
        Assert.NotNull(doc.GetFoliageLayer("meadow"));

        Assert.True(editing.Undo());
        Assert.Null(doc.GetFoliageLayer("meadow"));
    }

    [Fact]
    public void Remove_round_trips_and_missing_is_rejected_before_history_changes()
    {
        TileEditingDocument editing = Editing(out TileWorldDocument doc);
        TileFoliageLayer layer = Layer();
        doc.SetFoliageLayer(layer);

        editing.Execute(new RemoveFoliageLayerCommand(doc, "meadow"));
        Assert.Null(doc.GetFoliageLayer("meadow"));
        Assert.True(editing.Undo());
        Assert.Same(layer, doc.GetFoliageLayer("meadow"));

        int depth = editing.History.UndoDepth;
        string hash = TileWorldHash.OfWorld(doc);
        TileWorldException ex = Assert.Throws<TileWorldException>(() => new RemoveFoliageLayerCommand(doc, "missing"));
        Assert.Equal(TileWorldRefusal.FoliageLayerMissing, ex.Reason);
        Assert.Equal("missing", ex.LayerId);
        Assert.Equal(depth, editing.History.UndoDepth);
        Assert.Equal(hash, TileWorldHash.OfWorld(doc));
        Assert.Same(layer, doc.GetFoliageLayer("meadow"));
        Assert.Same(layer, Assert.Single(doc.FoliageLayers));
    }

    [Fact]
    public void Replacement_dirty_rect_covers_both_old_and_new_extents_and_planes()
    {
        TileEditingDocument editing = Editing(out TileWorldDocument doc);
        doc.SetFoliageLayer(Layer(plane: 0));
        TileFoliageLayer moved = Layer(plane: 1, originX: 100f, originZ: 100f);

        var command = new SetFoliageLayerCommand(doc, moved);
        editing.Execute(command);

        Assert.Equal(2, command.DirtyRects.Count());
        Assert.Contains(command.DirtyRects, d => d.Plane == 0 && d.Rect.Contains(-1, 3));
        Assert.Contains(command.DirtyRects, d => d.Plane == 1 && d.Rect.Contains(40, -40));
    }

    /// <summary>A rebake clears what a game wrote into a tile, so the tiles that lost it count the rebaked regions.</summary>
    [Theory]
    [InlineData("layer", 0)]
    [InlineData("layer set twice", 0)]
    [InlineData("layer inside a game command", 0)]
    [InlineData("layer and a tile in another region", 1)]
    [InlineData("tiles far away, the layer and a tile under it, inside a game command", 2)]
    [InlineData("tiles around and the layer, inside a game command", 1)]
    [Trait("Issue", "2494")]
    public void A_changed_layer_is_named_once_and_rebakes_no_region(string edit, int rebaked)
    {
        const TileCollisionFlags ofTheGame = TileCollisionFlags.ProjectileBlocked;
        RegionCoord[] regions = [.. Enumerable.Range(0, 24).Select(rx => new RegionCoord(rx, 0))];
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1, regions);
        doc.TileSize = 1f;
        var editing = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        var layer = new SetFoliageLayerCommand(doc, Layer(originX: 4f, originZ: -4.5f));
        Assert.Equal(new TileRect(4, 4, 2, 1), Assert.Single(layer.DirtyRects).Rect);
        SetTilesCommand Block(int x, int width = 1) => new(new(x, 4, width, 1), 0, null, null, null, null, TileSettings.Blocked);

        AssertStep(() => editing.Execute(edit switch
        {
            "layer" => layer,
            "layer set twice" => new CompositeCommand(edit, [layer, new SetFoliageLayerCommand(doc, Layer(originX: 34f, originZ: -4.5f))]),
            "layer inside a game command" => new GameCommand(layer),
            "layer and a tile in another region" => new CompositeCommand(edit, [layer, Block(5 * TileRegion.Size + 4)]),
            "tiles far away, the layer and a tile under it, inside a game command" =>
                new GameCommand(Block(5 * TileRegion.Size + 2, width: 8), layer, Block(4)),
            _ => new GameCommand(Block(2, width: 8), layer),
        }));
        AssertStep(() => editing.Undo());
        AssertStep(() => editing.Redo());

        void AssertStep(Action step)
        {
            foreach (var region in regions) editing.Collision.Or(region.OriginX + 4, 4, 0, ofTheGame);
            editing.AcknowledgeRebuilds();
            step();
            Assert.Equal(rebaked, regions.Count(region => !editing.Collision.Get(region.OriginX + 4, 4, 0).HasFlag(ofTheGame)));
            Assert.Equal(new TileDirtyRect(new(4, 4, edit == "layer set twice" ? 32 : 2, 1), 0) { FoliageLayerId = "meadow" },
                Assert.Single(editing.PendingRebuilds, area => area.FoliageLayerId is not null));
            Assert.Equal(rebaked, editing.PendingRebuilds.Count - 1);
        }
    }

    [Fact]
    public void A_layer_that_changes_its_plane_in_a_composite_is_named_once_on_each_plane()
    {
        TileEditingDocument editing = Editing(out TileWorldDocument doc);
        editing.Execute(new CompositeCommand("Move the layer",
        [
            new SetFoliageLayerCommand(doc, Layer(plane: 0)), new SetFoliageLayerCommand(doc, Layer(plane: 1)),
            new SetFoliageLayerCommand(doc, Layer("shore", plane: 1)),
        ]));

        Assert.Equal([("meadow", 0), ("meadow", 1), ("shore", 1)],
            editing.PendingRebuilds.Select(area => (area.FoliageLayerId, area.Plane)).Order());
    }

    /// <summary>Declares nothing, so the editor learns of the parts from their records.</summary>
    sealed class GameCommand(params ITileCommand[] parts) : TileCommandBase("Game command")
    {
        public override void Apply(TileWorldDocument doc)
        {
            foreach (ITileCommand part in parts) part.Apply(doc);
        }

        public override void Revert(TileWorldDocument doc)
        {
            for (int i = parts.Length - 1; i >= 0; i--) parts[i].Revert(doc);
        }
    }
}
