using System;
using System.Collections.Generic;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileCatalogClockTests
{
    public static TheoryData<string, string> ListCases()
    {
        var data = new TheoryData<string, string>();
        string[] operations = ["replace", "add", "range", "insert", "remove", "remove at", "remove all", "clear", "reverse",
            "sort comparison", "sort comparer", "sort default", "same item", "same list", "same order", "remove missing",
            "remove all missing", "empty range", "clear empty", "reverse single", "capacity", "read"];
        foreach (string list in new[] { "tags", "surfaces", "boxes" })
            foreach (string operation in operations)
                if (operation != "sort default" || list == "tags") data.Add(list, operation);
        return data;
    }

    [Theory]
    [MemberData(nameof(ListCases))]
    public void CatalogListWritesCountOnceAndNoOpsKeepTheImage(string list, string operation)
    {
        var catalog = Catalog();
        var entry = catalog.Archetype("tree")!;
        switch (list)
        {
            case "tags": Check(entry.Tags!, "extra", StringComparer.Ordinal.Compare, tags => entry.Tags = tags); break;
            case "surfaces": Check(entry.WalkSurfaces!, new TileWalkSurface { Height = 9 },
                static (a, b) => a.Height.CompareTo(b.Height), surfaces => entry.WalkSurfaces = surfaces); break;
            case "boxes": Check(entry.CollisionBoxes!, new TileCollisionBox { MinX = 9 },
                static (a, b) => a.MinX.CompareTo(b.MinX), boxes => entry.CollisionBoxes = boxes); break;
            default: throw new ArgumentOutOfRangeException(nameof(list));
        }

        void Check<T>(TileList<T> items, T fresh, Comparison<T> compare, Action<TileList<T>> assign) where T : class
        {
            if (operation == "clear empty") items.Clear();
            if (operation == "reverse single") items.RemoveAt(1);
            var image = Capture(catalog);
            Assert.True(image.MatchesValues(catalog));
            long before = TileCatalogWrites.Count;
            bool changed = true;
            switch (operation)
            {
                case "replace": items[0] = fresh; break;
                case "add": items.Add(fresh); break;
                case "range": items.AddRange([fresh]); break;
                case "insert": items.Insert(1, fresh); break;
                case "remove": Assert.True(items.Remove(items[0])); break;
                case "remove at": items.RemoveAt(0); break;
                case "remove all":
                    T first = items[0];
                    Assert.Equal(1, items.RemoveAll(item => ReferenceEquals(item, first)));
                    break;
                case "clear": items.Clear(); break;
                case "reverse": items.Reverse(); break;
                case "sort comparison": items.Sort(compare); break;
                case "sort comparer": items.Sort(Comparer<T>.Create(compare)); break;
                case "sort default": items.Sort(); break;
                default:
                    changed = false;
                    switch (operation)
                    {
                        case "same item": items[0] = items[0]; break;
                        case "same list": assign(items); break;
                        case "same order": items.Sort((a, b) => compare(b, a)); break;
                        case "remove missing": Assert.False(items.Remove(fresh)); break;
                        case "remove all missing": Assert.Equal(0, items.RemoveAll(_ => false)); break;
                        case "empty range": items.AddRange([]); break;
                        case "clear empty": items.Clear(); break;
                        case "reverse single": items.Reverse(); break;
                        case "capacity": items.EnsureCapacity(32); break;
                        case "read": Assert.Same(items[0], items.Find(item => ReferenceEquals(item, items[0]))); break;
                        default: throw new ArgumentOutOfRangeException(nameof(operation));
                    }
                    break;
            }

            Assert.Equal(before + (changed ? 1 : 0), TileCatalogWrites.Count);
            Assert.Equal(!changed, image.MatchesValues(catalog));
        }
    }
}
