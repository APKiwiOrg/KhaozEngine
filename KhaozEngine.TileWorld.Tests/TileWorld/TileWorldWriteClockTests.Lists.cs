using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldWriteClockTests
{
    private static readonly string[] RegionLists = ["objects", "markers", "object tags", "marker tags"];
    private static readonly string[] ListOwners = [.. RegionLists, "catalog paths"];
    private static readonly string[] ListWrites = ["Item", "Add", "AddRange", "Insert", "Remove", "RemoveAt", "RemoveAll", "Clear",
        "Sort", "SortComparer", "SortDefault", "Reverse", "EnsureCapacity", "RemoveMissing", "RemoveAllMissing", "ClearEmpty",
        "AddRangeEmpty", "SameItem", "SameOrder", "ReverseOne"];

    private static void CheckList(ClockWorld world, string row, bool lend)
    {
        string[] names = row.Split('/');
        string operation = names[1];
        switch (names[0])
        {
            case "objects": Check(world.Region.Objects, new TileObject { ArchetypeId = "new" }, static item => item.ArchetypeId, Edit()); break;
            case "markers": Check(world.Region.Markers, new TileMarker { Name = "new" }, static item => item.Name, Edit()); break;
            case "object tags": Check(world.Item.Tags!, "new", static item => item, Edit()); break;
            case "marker tags": Check(world.Marker.Tags!, "new", static item => item, Edit()); break;
            case "catalog paths": Check(world.Doc.CatalogPaths, "new", static item => item, Part(Header)); break;
            default: throw new ArgumentOutOfRangeException(nameof(row));
        }

        void Check<T>(TileList<T> list, T next, Func<T, string> key, Change changed) where T : class
        {
            int Compare(T left, T right) => StringComparer.Ordinal.Compare(key(left), key(right));
            Change expected = changed;
            Action write;
            switch (operation)
            {
                case "Item": write = () => list[0] = next; break;
                case "Add": write = () => list.Add(next); break;
                case "AddRange": write = () => list.AddRange([next]); break;
                case "Insert": write = () => list.Insert(1, next); break;
                case "Remove": write = () => Assert.True(list.Remove(list[0])); break;
                case "RemoveAt": write = () => list.RemoveAt(0); break;
                case "RemoveAll": write = () => Assert.Equal(1, list.RemoveAll(item => key(item) == key(list[0]))); break;
                case "Clear": write = list.Clear; break;
                case "Sort": write = () => list.Sort(Compare); break;
                case "SortComparer": write = () => list.Sort(Comparer<T>.Create(Compare)); break;
                case "SortDefault": write = list.Sort; break;
                case "Reverse": write = list.Reverse; break;
                case "EnsureCapacity": write = () => list.EnsureCapacity(64); expected = None; break;
                case "RemoveMissing": write = () => Assert.False(list.Remove(next)); expected = None; break;
                case "RemoveAllMissing": write = () => Assert.Equal(0, list.RemoveAll(_ => false)); expected = None; break;
                case "ClearEmpty": list.Clear(); write = list.Clear; expected = None; break;
                case "AddRangeEmpty": write = () => list.AddRange([]); expected = None; break;
                case "SameItem": write = () => list[0] = list[0]; expected = None; break;
                case "SameOrder": write = () => list.Sort((left, right) => Compare(right, left)); expected = None; break;
                case "ReverseOne": list.RemoveAt(1); write = list.Reverse; expected = None; break;
                default: throw new ArgumentOutOfRangeException(nameof(row));
            }
            world.Check(lend, write, expected);
        }
    }
}
