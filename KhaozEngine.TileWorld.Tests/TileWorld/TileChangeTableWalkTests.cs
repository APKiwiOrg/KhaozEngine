using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileChangeTableWalkTests
{
    private static readonly RegionCoord Home = default, East = new(1, 0);
    private enum Kind { Region, Tile, Object, Marker, Name }
    private readonly record struct Key(Kind Kind, RegionCoord Region, int Index = 0);
    private sealed record ObjectRow(long Id, string Archetype, int X, int Z, int Plane, int Rotation, string? Tag);
    private sealed record MarkerRow(string Name, int X, int Z, int Plane, string? Tag);

    [NativeTheory]
    [InlineData(118)]
    [InlineData(815)]
    public void TheTablePredictsReplayAndConflictsBeforeTheCall(int seed)
    {
        var world = new TileWorldDocument { Id = "walk", PlaneCount = 2 };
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
                bool changed = before.Count != table.Count ||
                    before.Any(entry => !Equals(entry.Value, table.GetValueOrDefault(entry.Key)));
                Assert.Equal(changed, record.HasChanges);
                if (changed)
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
                    var conflict = entry.Project(table, forward, out var projected);
                    if (conflict is null)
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
                        AssertConflict(conflict.Value.Key, conflict.Value.Row, refusal);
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
            var actual = world.GetRegion(key)!.Markers;
            string name = key == Home ? "home" : "east";
            int field = random.Next(5);
            if (table.TryGetValue(marker, out var prior))
            {
                var row = (MarkerRow)prior;
                var item = actual[0];
                switch (field)
                {
                    case 0: actual.RemoveAt(0); table.Remove(marker); break;
                    case 1: table[marker] = row with { X = item.X = key.OriginX + random.Next(4) }; break;
                    case 2: table[marker] = row with { Z = item.Z = random.Next(4) }; break;
                    case 3: table[marker] = row with { Plane = item.Plane = random.Next(2) }; break;
                    case 4:
                        string tag = $"tag{random.Next(4)}";
                        item.Tags = [tag];
                        table[marker] = row with { Tag = tag };
                        break;
                }
            }
            else
            {
                int x = key.OriginX + random.Next(4);
                world.SetMarker(name, x, 1, 0);
                table.Add(marker, new MarkerRow(name, x, 1, 0, null));
            }
        }
        else
        {
            var objectKey = new Key(Kind.Object, key);
            long id = key == Home ? 101 : 102;
            var actual = world.GetRegion(key)!.Objects;
            int field = random.Next(7);
            if (table.TryGetValue(objectKey, out var prior))
            {
                var row = (ObjectRow)prior;
                var item = actual[0];
                switch (field)
                {
                    case 0: actual.RemoveAt(0); table.Remove(objectKey); break;
                    case 1: table[objectKey] = row with { X = item.X = key.OriginX + random.Next(4) }; break;
                    case 2: table[objectKey] = row with { Z = item.Z = random.Next(4) }; break;
                    case 3: table[objectKey] = row with { Plane = item.Plane = random.Next(2) }; break;
                    case 4: table[objectKey] = row with { Rotation = item.Rotation = random.Next(4) }; break;
                    case 5: table[objectKey] = row with { Archetype = item.ArchetypeId = "tree" + random.Next(3) }; break;
                    case 6:
                        string tag = $"tag{random.Next(4)}";
                        item.Tags = [tag];
                        table[objectKey] = row with { Tag = tag };
                        break;
                }
                world.RebuildObjectIndex();
            }
            else
            {
                int rotation = random.Next(4);
                world.AddObjectWithId(id, "tree", key.OriginX + 3, 1, 0, rotation, null);
                table.Add(objectKey, new ObjectRow(id, "tree", key.OriginX + 3, 1, 0, rotation, null));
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
                actual.Add(new(Kind.Object, key), new ObjectRow(item.Id, item.ArchetypeId, item.X, item.Z,
                    item.Plane, item.Rotation, item.Tags is null ? null : Assert.Single(item.Tags)));
            }
            foreach (var marker in region.Markers)
            {
                actual.Add(new(Kind.Marker, key), new MarkerRow(marker.Name, marker.X, marker.Z,
                    marker.Plane, marker.Tags is null ? null : Assert.Single(marker.Tags)));
            }
        }
        return actual;
    }

    private static void AssertTable(Dictionary<Key, object> expected, Dictionary<Key, object> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (key, value) in expected) Assert.Equal(value, actual.GetValueOrDefault(key));
    }

    private static void AssertConflict(Key key, object? row, TileWorldException refusal)
    {
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(key.Kind == Kind.Name ? null : (RegionCoord?)key.Region, refusal.Region);
        switch (key.Kind)
        {
            case Kind.Name: Assert.Equal(nameof(TileWorldDocument.DisplayName), refusal.Field); break;
            case Kind.Tile:
                Assert.Equal(new TileCoord(key.Region.OriginX + key.Index, key.Region.OriginZ, 0), refusal.Tile);
                Assert.Equal("underlay", refusal.LayerName);
                break;
            case Kind.Object: Assert.Equal(((ObjectRow)row!).Id, refusal.ObjectId); break;
            case Kind.Marker: Assert.Equal(((MarkerRow)row!).Name, refusal.MarkerName); break;
        }
    }

    private sealed record Transition(TileWorldChange Change, Dictionary<Key, object> Before, Dictionary<Key, object> After)
    {
        internal (Key Key, object? Row)? Project(Dictionary<Key, object> current, bool forward, out Dictionary<Key, object> projected)
        {
            var (expected, target) = forward ? (Before, After) : (After, Before);
            projected = new(current);
            Key[] keys = [.. expected.Keys.Union(target.Keys).Where(key => !Equals(expected.GetValueOrDefault(key), target.GetValueOrDefault(key)))];
            foreach (var key in keys)
            {
                var regionKey = new Key(Kind.Region, key.Region);
                if (key.Kind is Kind.Tile or Kind.Object or Kind.Marker &&
                    expected.ContainsKey(regionKey) == target.ContainsKey(regionKey) && !current.ContainsKey(regionKey))
                    return (regionKey, null);
                var before = expected.GetValueOrDefault(key);
                var after = target.GetValueOrDefault(key);
                var found = current.GetValueOrDefault(key);
                if (!Equals(found, before)) return (key, before ?? after);
                if (key.Kind == Kind.Region && before is not null)
                    foreach (var other in expected.Keys.Union(current.Keys).Where(other => other.Region == key.Region).OrderBy(other => other.Kind))
                    {
                        var wanted = expected.GetValueOrDefault(other);
                        var actual = current.GetValueOrDefault(other);
                        if (!Equals(wanted, actual)) return (other, wanted ?? actual);
                    }
                if (target.TryGetValue(key, out var next)) projected[key] = next;
                else projected.Remove(key);
            }
            return null;
        }

    }
}
