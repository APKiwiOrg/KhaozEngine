using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

[Collection("AllocSensitive")]
public sealed partial class TileCatalogClockTests
{
    private static readonly Type[] EntryTypes = [typeof(GroundMaterial), typeof(GroundMaterialFeather), typeof(GroundMaterialSteep),
        typeof(TileObjectArchetype), typeof(TileWalkSurface), typeof(TileCollisionBox)];

    public static IEnumerable<object[]> EntryProperties()
    {
        foreach (Type type in EntryTypes)
            foreach (PropertyInfo property in type.GetProperties().Where(property => property.SetMethod?.IsPublic == true))
                yield return [type.Name, property.Name];
    }

    [Theory]
    [MemberData(nameof(EntryProperties))]
    public void EachCatalogFieldMovesTheCountAndInvalidatesTheCapturedImage(string entryType, string field)
    {
        TileWorldCatalogs catalog = Catalog();
        var image = Capture(catalog);
        GroundMaterial material = catalog.Material(1)!;
        TileObjectArchetype archetype = catalog.Archetype("tree")!;
        object entry = entryType switch
        {
            nameof(GroundMaterial) => material,
            nameof(GroundMaterialFeather) => material.Feather!,
            nameof(GroundMaterialSteep) => material.Steep!,
            nameof(TileObjectArchetype) => archetype,
            nameof(TileWalkSurface) => archetype.WalkSurfaces![0],
            nameof(TileCollisionBox) => archetype.CollisionBoxes![0],
            _ => throw new ArgumentOutOfRangeException(nameof(entryType)),
        };
        PropertyInfo property = entry.GetType().GetProperty(field)!;
        object next = SecondValue(property, entry);
        Assert.True(image.MatchesValues(catalog));
        long before = TileCatalogWrites.Count;
        property.SetValue(entry, next);
        Assert.Equal(before + 1, TileCatalogWrites.Count);
        Assert.False(image.MatchesValues(catalog));
    }

    [Fact]
    public void AnEqualAssignmentAdvancesTheCountAndKeepsTheImageEqual()
    {
        TileWorldCatalogs catalog = Catalog();
        var image = Capture(catalog);
        var material = catalog.Material(1)!;
        long before = TileCatalogWrites.Count;
        material.Name = material.Name;
        Assert.Equal(before + 1, TileCatalogWrites.Count);
        Assert.True(image.MatchesValues(catalog));
    }

    [Fact]
    public void AValueIsStoredBeforeItsWriteIsCounted()
    {
        long place = 0;
        TileCatalogWrites.Set(ref place, 41, ref place);
        Assert.Equal(42, place);
    }

    [Fact]
    public async Task ConcurrentLoadsAndWritesToSeparateCatalogsShareOneCount()
    {
        using var start = new Barrier(2);
        long before = TileCatalogWrites.Count;
        GroundMaterial[] entries = await Task.WhenAll(LoadAndWrite("first", 20, 27), LoadAndWrite("second", 40, 51));
        Assert.Equal(("first", "second"), (entries[0].Name, entries[1].Name));
        Assert.Equal((27f, 51f), (entries[0].TilesPerMetre, entries[1].TilesPerMetre));
        Assert.Equal(before + 2 * 3 + (27 - 20 + 1) + (51 - 40 + 1), TileCatalogWrites.Count);

        Task<GroundMaterial> LoadAndWrite(string name, int lower, int upper) => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            var catalog = TileWorldCatalogs.LoadJson($$"""{ "materials": [ { "id": 1, "name": "{{name}}", "color": "#ffffff" } ] }""", name);
            GroundMaterial entry = catalog.Material(1)!;
            for (int i = lower; i <= upper; i++) entry.TilesPerMetre = i;
            return entry;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [Fact]
    public void CatalogMembershipViewsDoNotExposeAWritableDictionary()
    {
        TileWorldCatalogs catalog = Catalog();
        Check(catalog.Materials, catalog.Materials, (ushort)1, catalog.Material(1)!);
        Check(catalog.Archetypes, catalog.Archetypes, "tree", catalog.Archetype("tree")!);

        static void Check<TKey, T>(IReadOnlyDictionary<TKey, T> view, IReadOnlyDictionary<TKey, T> next, TKey key, T value)
            where TKey : notnull where T : class
        {
            Assert.Same(view, next);
            Assert.False(view is IDictionary<TKey, T> or IDictionary);
            Assert.True(view.ContainsKey(key));
            Assert.True(view.TryGetValue(key, out var match));
            Assert.Same(value, match);
            Assert.Same(value, view[key]);
            Assert.Equal(key, Assert.Single(view).Key);
            Assert.Equal(key, Assert.Single(view.Keys));
            Assert.Same(value, Assert.Single(view.Values));
            CheckPart(view.Keys, key);
            CheckPart(view.Values, value);
        }

        static void CheckPart<T>(IEnumerable<T> part, T item)
        {
            if (part is ICollection exposed) Assert.False(exposed.SyncRoot is IDictionary);
            var items = Assert.IsAssignableFrom<ICollection<T>>(part);
            Assert.True(items.IsReadOnly);
            Assert.True(items.Contains(item));
            var copy = new T[2];
            items.CopyTo(copy, 1);
            Assert.Equal(item, copy[1]);
            Assert.Throws<NotSupportedException>(items.Clear);
            Assert.Throws<NotSupportedException>(() => items.Remove(item));
            Assert.Throws<NotSupportedException>(() => items.Add(item));
            Assert.True(part.TryGetNonEnumeratedCount(out int count));
            Assert.Equal(1, count);
        }
    }

    [Fact]
    public void AssigningCatalogListsCopiesTheContainerAndSharesItsEntryValues()
    {
        var source = Catalog().Archetype("tree")!;
        var target = Catalog().Archetype("tree")!;
        var input = new List<string> { "ordinary" };
        long before = TileCatalogWrites.Count;
        source.Tags = input;
        input.Add("external");
        target.Tags = source.Tags;
        target.WalkSurfaces = source.WalkSurfaces;
        Assert.Equal(before + 3, TileCatalogWrites.Count);
        Assert.Equal("ordinary", Assert.Single(source.Tags));
        Assert.NotSame(source.Tags, target.Tags);
        Assert.NotSame(source.WalkSurfaces, target.WalkSurfaces);
        Assert.Same(source.WalkSurfaces![0], target.WalkSurfaces![0]);

        target.Tags!.Add("target");
        target.WalkSurfaces.Add(null!);
        Assert.Equal("ordinary", Assert.Single(source.Tags));
        Assert.NotEqual(source.WalkSurfaces.Count, target.WalkSurfaces.Count);
        Assert.Null(target.WalkSurfaces[^1]);

        var box = new TileCollisionBox();
        TileCollisionBox[] external = [box];
        target.CollisionBoxes = external;
        external[0] = new TileCollisionBox();
        Assert.Same(box, Assert.Single(target.CollisionBoxes!));
    }

    [Fact]
    public void CatalogListJsonPreservesNullItemsAndEmptyArrays()
    {
        var entry = new TileObjectArchetype { Tags = [null!, "tag"], WalkSurfaces = [null!], CollisionBoxes = [] };
        string json = JsonSerializer.Serialize(entry);
        var loaded = JsonSerializer.Deserialize<TileObjectArchetype>(json)!;
        Assert.Equal(new string?[] { null, "tag" }, loaded.Tags!.ToArray());
        Assert.Null(Assert.Single(loaded.WalkSurfaces!));
        Assert.Empty(loaded.CollisionBoxes!);

        long before = TileCatalogWrites.Count;
        loaded.Tags!.Add("after read");
        Assert.Equal(before + 1, TileCatalogWrites.Count);
    }

    private static TileWorldCatalogs Catalog() => TileWorldCatalogs.FromRows(new TileCatalogRows(
        [new(1, "clock", false, new GroundMaterial { Id = 1, Name = "stone", Feather = new() { WidthMetres = 0.2f }, Steep = new() { Material = 3 } })],
        [new("tree", "clock", false, new TileObjectArchetype
        {
            Id = "tree", Name = "Tree", MeshRef = "tree.glb", Tags = ["z", "a"], CollisionKind = TileCollisionKind.Solid,
            WalkSurfaces = [new() { Height = 2 }, new() { Height = 1 }],
            CollisionBoxes = [new() { MinX = 2, MaxX = 3 }, new() { MinX = 1, MaxX = 2 }],
        })]));

    private static TileCatalogImage Capture(TileWorldCatalogs catalog) => new(catalog, TileCatalogRows.Stage(catalog)!);

    private static object SecondValue(PropertyInfo property, object entry)
    {
        object? old = property.GetValue(entry);
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().First(value => !value.Equals(old));
        if (type == typeof(float)) return (old is float value ? value : 0f) + 0.5f;
        if (type == typeof(string)) return (string?)old + " revised";
        if (type == typeof(GroundMaterialFeather)) return new GroundMaterialFeather { WidthMetres = 0.5f, Breakup = 0.9f };
        if (type == typeof(GroundMaterialSteep)) return new GroundMaterialSteep { Material = 9, FromDegrees = 40 };
        if (type == typeof(TileList<string>)) return new TileList<string>(["x", "y"]);
        if (type == typeof(TileList<TileWalkSurface>)) return new TileList<TileWalkSurface>([new() { Height = 8 }, new() { Height = 1 }]);
        if (type == typeof(TileList<TileCollisionBox>)) return new TileList<TileCollisionBox>([new() { MinX = 4 }, new() { MinX = 1 }]);
        return old switch
        {
            int value => value + 1,
            ushort value => (ushort)(value + 1),
            bool value => !value,
            _ => throw new InvalidOperationException($"No second value for {entry.GetType().Name}.{property.Name}."),
        };
    }
}
