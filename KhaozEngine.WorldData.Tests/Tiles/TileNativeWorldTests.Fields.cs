using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    public static IEnumerable<object[]> AuthoredFields()
    {
        Type[] types = [typeof(TileWorldDocument), typeof(TileObject), typeof(TileMarker), typeof(GroundMaterial),
            typeof(GroundMaterialFeather), typeof(GroundMaterialSteep), typeof(TileObjectArchetype), typeof(TileWalkSurface), typeof(TileCollisionBox)];
        foreach (Type type in types)
            foreach (PropertyInfo property in type.GetProperties().Where(property => property.SetMethod?.IsPublic == true))
                yield return [type.Name, property.Name];
    }

    [NativeTheory]
    [MemberData(nameof(AuthoredFields))]
    public void EachWritableFieldSurvivesNativePreparationAndReadback(string target, string field)
    {
        var doc = new TileWorldDocument { Id = "fields", DisplayName = "original", PlaneCount = 2 };
        var world = TileNativeWorld.Of(doc);
        try
        {
            switch (target)
            {
                case nameof(TileWorldDocument):
                    _ = world.Ask();
                    SetSecondValue(doc, field);
                    var manifest = Manifest(world.Ask()).Manifest;
                    AssertField(doc, manifest, field);
                    break;
                case nameof(TileObject):
                case nameof(TileMarker):
                    var region = doc.GetOrCreateRegion(Home);
                    var item = doc.AddObject("tree", Home.OriginX + 1, Home.OriginZ + 2, 0, 0, ["one"]);
                    var marker = doc.SetMarker("marker", Home.OriginX + 2, Home.OriginZ + 3, 0, ["two"]);
                    _ = world.Ask();
                    object member = target == nameof(TileObject) ? item : marker;
                    SetSecondValue(member, field);
                    AssertRegion(region, ReadRegion(world.Ask(), Home));
                    break;
                default:
                    var catalogs = PopulatedCatalog();
                    _ = world.Ask(catalogs);
                    object entry = Entry(catalogs, target);
                    SetSecondValue(entry, field);
                    Assert.Equal(TileCatalogRows.Stage(catalogs)!.Encode(), Catalog(world.Ask(catalogs)).Encode());
                    break;
            }
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void APartCanBeReplacedAndThenCleared(bool foliage)
    {
        var doc = new TileWorldDocument();
        var world = TileNativeWorld.Of(doc);
        try
        {
            doc.CatalogPaths.AddRange([null!, "", "part\ud800"]);
            var initial = Manifest(world.Ask()).Manifest;
            Assert.Equal(doc.CatalogPaths.ToArray(), initial.CatalogPaths.ToArray());
            Assert.Null(initial.FoliageLayers);
            Assert.Null(initial.Clearance);
            if (foliage) doc.SetFoliageLayer(new("grass", 0, 2, 3, 0.5f, 1, 1, [72], 91, 1, 0.5f, 3, 0.1f,
                [new("grass", 2)], allowedUnderlays: [1, 2], excludeIndoors: false, excludeSolidObjects: false, doorClearance: 1, edgeFade: 2));
            else doc.SetClearance(new("mesh", 0.25f, "waived", [new("rule", ["one"], ["two"], 0.12f)]));
            AssertManifest(TileManifestRows.Stage(doc, TileReadScope.Full).Manifest, Manifest(world.Ask()).Manifest);
            if (foliage) Assert.True(doc.RemoveFoliageLayer("grass"));
            else doc.SetClearance(null);
            var cleared = Manifest(world.Ask()).Manifest;
            Assert.Null(cleared.FoliageLayers);
            Assert.Null(cleared.Clearance);
        }
        finally { world.End(); }
    }

    private static TileWorldCatalogs PopulatedCatalog() => TileWorldCatalogs.FromRows(new TileCatalogRows(
        [new(1, "source", false, new GroundMaterial { Id = 1, Feather = new() { WidthMetres = 0.25f }, Steep = new() { Material = 2 } })],
        [new("tree", "source", false, new TileObjectArchetype
        {
            Id = "tree", MeshRef = "tree.glb", CollisionKind = TileCollisionKind.Solid, Tags = ["one"],
            WalkSurfaces = [new() { Height = 1 }], CollisionBoxes = [new() { MinY = -1, MaxY = 4 }],
        })]));

    private static object Entry(TileWorldCatalogs catalogs, string type) => type switch
    {
        nameof(GroundMaterial) => catalogs.Material(1)!,
        nameof(GroundMaterialFeather) => catalogs.Material(1)!.Feather!,
        nameof(GroundMaterialSteep) => catalogs.Material(1)!.Steep!,
        nameof(TileObjectArchetype) => catalogs.Archetype("tree")!,
        nameof(TileWalkSurface) => catalogs.Archetype("tree")!.WalkSurfaces![0],
        nameof(TileCollisionBox) => catalogs.Archetype("tree")!.CollisionBoxes![0],
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static void SetSecondValue(object entry, string field)
    {
        var property = entry.GetType().GetProperty(field)!;
        object? old = property.GetValue(entry);
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        object second = type.IsEnum ? Enum.GetValues(type).Cast<object>().First(value => !value.Equals(old)) : old switch
        {
            long value => value + 41,
            int value => value + 1,
            ushort value => (ushort)(value + 1),
            bool value => !value,
            float value => value + 0.25f,
            _ when type == typeof(float) => 1.25f,
            _ when type == typeof(string) => (string?)old + " changed",
            _ when type == typeof(TileList<string>) => new TileList<string>([null!, "", "half\ud800"]),
            _ when type == typeof(TileList<TileWalkSurface>) => new TileList<TileWalkSurface>([new() { Height = 4 }, null!]),
            _ when type == typeof(TileList<TileCollisionBox>) => new TileList<TileCollisionBox>([null!, new() { MaxY = 2 }]),
            _ when type == typeof(GroundMaterialFeather) => new GroundMaterialFeather { WidthMetres = 1, Breakup = 0.75f },
            _ when type == typeof(GroundMaterialSteep) => new GroundMaterialSteep { Material = 3, FromDegrees = 21 },
            _ => throw new InvalidOperationException($"No second value for {entry.GetType().Name}.{field}."),
        };
        property.SetValue(entry, second);
    }

    private static void AssertField(object authored, object read, string field) =>
        Assert.Equal(authored.GetType().GetProperty(field)!.GetValue(authored), read.GetType().GetProperty(field)!.GetValue(read));
}
