using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileChangeTableWalkTests
{
    private static readonly RegionCoord Home = default, East = new(1, 0);
    private enum Kind { Region, Tile, Object, Marker, Name }
    private readonly record struct Key(Kind Kind, RegionCoord Region, int Index = 0);

    [NativeTheory]
    [InlineData(118)]
    [InlineData(815)]
    public void TheTablePredictsReplayAndConflictsBeforeTheCall(int seed)
    {
        var world = new TileWorldDocument { Id = "walk", PlaneCount = 1 };
        world.GetOrCreateRegion(Home);
        var table = new Dictionary<Key, object> { [new(Kind.Region, Home)] = true, [new(Kind.Name, Home)] = "" };
        var undo = new Stack<Transition>();
        var redo = new Stack<Transition>();
        var random = new Random(seed);
        int count = Environment.GetEnvironmentVariable("KE_LONG_TILE_CHANGE_WALK") == "1" ? 5000 : 140;
        int passed = 0, refused = 0;
        var first = TileWorldChangeTests.Record(world, () => world.SetUnderlay(0, 0, 0, 1));
        var tile = new Key(Kind.Tile, Home);
        var painted = new Dictionary<Key, object>(table) { [tile] = (ushort)1 };
        undo.Push(new(first, new(table), painted));
        world.SetUnderlay(0, 0, 0, 2);
        table[tile] = (ushort)2;
        for (int turn = 0; turn < count; turn++)
        {
            int operation = turn == 0 ? 9 : random.Next(12);
            if (operation < 6)
            {
                var before = new Dictionary<Key, object>(table);
                var record = TileWorldChangeTests.Record(world, () => Edit(world, table, random));
                if (record.HasChanges)
                {
                    undo.Push(new(record, before, new(table)));
                    redo.Clear();
                }
                else AssertTable(before, table);
            }
            else if (operation < 9) Edit(world, table, random);
            else
            {
                bool forward = operation == 11;
                var source = forward ? redo : undo;
                if (source.TryPeek(out var entry))
                {
                    if (entry.TryApply(table, forward, out var projected))
                    {
                        Replay(entry.Change, world, forward);
                        source.Pop();
                        (forward ? undo : redo).Push(entry);
                        table = projected;
                        passed++;
                    }
                    else
                    {
                        var refusal = Assert.Throws<TileWorldException>(() => Replay(entry.Change, world, forward));
                        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
                        refused++;
                    }
                }
            }
            AssertTable(table, ReadWorld(world));
        }
        Assert.True(passed > 0);
        Assert.True(refused > 0);
    }

    private static void Replay(TileWorldChange change, TileWorldDocument world, bool forward)
    {
        if (forward) change.Redo(world);
        else change.Undo(world);
    }

    private static void Edit(TileWorldDocument world, Dictionary<Key, object> table, Random random)
    {
        RegionCoord key = random.Next(2) == 0 ? Home : East;
        int operation = random.Next(6);
        if (operation == 0)
        {
            if (key == Home) return;
            var presence = new Key(Kind.Region, key);
            if (table.ContainsKey(presence))
            {
                world.DeleteRegion(key);
                foreach (var entry in table.Keys.Where(entry => entry.Region == key).ToArray()) table.Remove(entry);
            }
            else
            {
                world.GetOrCreateRegion(key);
                table.Add(presence, true);
            }
            return;
        }
        if (operation == 1)
        {
            string name = $"world {random.Next(4)}";
            table[new(Kind.Name, Home)] = world.DisplayName = name;
            return;
        }
        if (!table.ContainsKey(new(Kind.Region, key))) return;
        if (operation < 4)
        {
            int tile = random.Next(4);
            ushort underlay = (ushort)random.Next(4);
            world.SetUnderlay(key.OriginX + tile, 0, 0, underlay);
            var cell = new Key(Kind.Tile, key, tile);
            if (underlay == 0) table.Remove(cell);
            else table[cell] = underlay;
        }
        else if (operation == 4)
        {
            var marker = new Key(Kind.Marker, key);
            string name = key == Home ? "home" : "east";
            if (table.Remove(marker)) world.RemoveMarker(name);
            else
            {
                int local = random.Next(4);
                world.SetMarker(name, key.OriginX + local, 1, 0);
                table.Add(marker, local);
            }
        }
        else
        {
            var objectKey = new Key(Kind.Object, key);
            long id = key == Home ? 101 : 102;
            if (table.Remove(objectKey)) world.RemoveObject(id);
            else
            {
                int rotation = random.Next(4);
                world.AddObjectWithId(id, "tree", key.OriginX + 3, 1, 0, rotation, null);
                table.Add(objectKey, rotation);
            }
        }
    }

    private static Dictionary<Key, object> ReadWorld(TileWorldDocument world)
    {
        var actual = new Dictionary<Key, object> { [new(Kind.Name, Home)] = world.DisplayName };
        foreach (var (key, region) in world.Regions)
        {
            actual.Add(new(Kind.Region, key), true);
            for (int i = 0; i < 4; i++)
            {
                ushort tile = world.GetUnderlay(key.OriginX + i, 0, 0);
                if (tile != 0) actual.Add(new(Kind.Tile, key, i), tile);
            }
            foreach (var item in region.Objects)
            {
                Assert.Equal(key == Home ? 101 : 102, item.Id);
                actual.Add(new(Kind.Object, key), item.Rotation);
            }
            foreach (var marker in region.Markers)
            {
                Assert.Equal(key == Home ? "home" : "east", marker.Name);
                actual.Add(new(Kind.Marker, key), marker.X - key.OriginX);
            }
        }
        return actual;
    }

    private static void AssertTable(Dictionary<Key, object> expected, Dictionary<Key, object> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (key, value) in expected) Assert.Equal(value, actual.GetValueOrDefault(key));
    }

    private sealed record Transition(TileWorldChange Change, Dictionary<Key, object> Before, Dictionary<Key, object> After)
    {
        internal bool TryApply(Dictionary<Key, object> current, bool forward, out Dictionary<Key, object> projected)
        {
            var (expected, target) = forward ? (Before, After) : (After, Before);
            projected = new(current);
            Key[] keys = [.. expected.Keys.Union(target.Keys).Where(key => !Equals(expected.GetValueOrDefault(key), target.GetValueOrDefault(key)))];
            foreach (var key in keys)
            {
                var regionKey = new Key(Kind.Region, key.Region);
                if (key.Kind is Kind.Tile or Kind.Object or Kind.Marker &&
                    expected.ContainsKey(regionKey) == target.ContainsKey(regionKey) && !current.ContainsKey(regionKey)) return false;
                if (!Equals(current.GetValueOrDefault(key), expected.GetValueOrDefault(key))) return false;
                if (key.Kind == Kind.Region && current.Keys.Any(other => other.Region == key.Region &&
                    !Equals(current.GetValueOrDefault(other), expected.GetValueOrDefault(other)))) return false;
                if (target.TryGetValue(key, out var next)) projected[key] = next;
                else projected.Remove(key);
            }
            return true;
        }
    }
}
