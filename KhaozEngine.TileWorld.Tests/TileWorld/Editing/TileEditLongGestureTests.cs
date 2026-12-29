using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

[Collection("AllocSensitive")]
public sealed class TileEditLongGestureTests
{
    [Theory]
    [InlineData("merging game command")]
    [InlineData("drag that rests")]
    [Trait("Issue", "2300")]
    public void A_long_gesture_keeps_its_memory_per_apply_and_replays_whole(string gesture)
    {
        const int applies = 4000, window = 200;
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        long tree = doc.AddObject("tree", 20, 62, 0, 0).Id;
        var before = TileWorldHash.OfWorld(doc);
        var history = new TileEditHistory();
        long early = 0, late = 0;

        for (int i = 0; i < applies; i++)
        {
            ITileCommand next = gesture == "drag that rests"
                ? new MoveObjectCommand(catalogs, tree, 21 + i / 2 % 2, 62, 0)
                : new Stroke(i % 64, i / 64 % 60, capacity: i == 0 ? applies : 1);
            long start = GC.GetAllocatedBytesForCurrentThread();
            history.Execute(doc, next);
            long used = GC.GetAllocatedBytesForCurrentThread() - start;
            if (i is >= window and < 2 * window) early += used;
            if (i >= applies - window) late += used;
        }

        Assert.Equal(1, history.UndoDepth);
        Assert.True(late < 2 * early, $"An apply used {early / window} bytes early in the gesture and {late / window} at its end.");
        var after = TileWorldHash.OfWorld(doc);
        Assert.True(history.Undo(doc));
        Assert.Equal(before, TileWorldHash.OfWorld(doc));
        Assert.True(history.Redo(doc));
        Assert.Equal(after, TileWorldHash.OfWorld(doc));
    }

    sealed class Stroke(int x, int z, int capacity) : TileCommandBase("Stroke")
    {
        readonly List<SetTilesCommand> _tiles = new(capacity) { new(new(x, z, 1, 1), 0, 2, null, null, null, null) };

        public override void Apply(TileWorldDocument doc) => _tiles.ForEach(tile => tile.Apply(doc));

        public override void Revert(TileWorldDocument doc)
        {
            for (int i = _tiles.Count - 1; i >= 0; i--) _tiles[i].Revert(doc);
        }

        public override bool TryMerge(ITileCommand next)
        {
            if (next is not Stroke stroke) return false;
            _tiles.AddRange(stroke._tiles);
            return true;
        }
    }
}
