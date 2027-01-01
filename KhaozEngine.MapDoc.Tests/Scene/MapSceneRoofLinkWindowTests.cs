using System;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Scene;

/// <summary>The village with a group of two rooms that lie far apart, in the hut a and in the bath. A link of the map over the canopy can name it.</summary>
public sealed class MapSceneRoofLinkWindowTests
{
    /// <summary>A plant window asks for these and for no objects.</summary>
    const MapSceneChannels WithoutObjects = MapSceneChannels.Terrain | MapSceneChannels.Rooms | MapSceneChannels.Annotations;

    [Theory]
    [InlineData(MapSceneChannels.All)]
    [InlineData(WithoutObjects)]
    public void AWindowOverTheRoof_HoldsItsLinkAndTheGroupThatItNames(MapSceneChannels channels)
    {
        Assert.Equal((true, true), Held(Acquire(true, 21, -19, 2, channels)));
    }

    [Theory]
    [InlineData(MapSceneChannels.All)]
    [InlineData(WithoutObjects)]
    public void AWindowInARoom_HoldsTheGroupThatNoLinkNames(MapSceneChannels channels)
    {
        Assert.Equal((false, true), Held(Acquire(false, 1.5f, -7, 1, channels)));
    }

    /// <summary>The ground between the two rooms, and between them and the canopy, belongs to none of them, also when no link names the group.</summary>
    [Theory]
    [InlineData(true, 3, -12, MapSceneChannels.All)]
    [InlineData(true, 3, -12, WithoutObjects)]
    [InlineData(true, 14, -12, MapSceneChannels.All)]
    [InlineData(true, 14, -12, WithoutObjects)]
    [InlineData(false, 3, -12, MapSceneChannels.All)]
    public void TheGroundBetweenFarRooms_HoldsNeitherThemNorTheirRoof(bool linked, float x, float z, MapSceneChannels channels)
    {
        var scene = Acquire(linked, x, z, 1, channels);
        Assert.Equal((false, false), Held(scene));
        Assert.Empty(scene.Placements);
    }

    static (bool Link, bool Group) Held(MapScopedScene scene) =>
        (scene.BuildingIntent.RoofLinks.Any(l => l.Id == "canopy-link"), scene.BuildingIntent.RoofGroups.Any(g => g.Id == "far-rooms"));

    static MapScopedScene Acquire(bool linked, float x, float z, float size, MapSceneChannels channels)
    {
        var (document, assets) = PrefabFixtures.Village();
        var intent = document.BuildingIntent!;
        var canopy = MapPrefabResolver.Expand(document, assets).BuildingIntent.Roofs.Single(r => r.Id.StartsWith("canopy/", StringComparison.Ordinal));
        MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
        MapRoofLinkDoc[] links = linked ? [new("canopy-link", canopy, [], [World(MapPrefabChildKind.RoofGroup, "far-rooms")], 3)] : [];
        document.BuildingIntent = new(1, links, [.. intent.RoofGroups, new("far-rooms", [World(MapPrefabChildKind.Record, "a/room"), World(MapPrefabChildKind.Record, "bath/pool")])],
            intent.Lights, intent.Markers)
        { Roofs = [.. intent.Roofs, canopy], Storeys = intent.Storeys };
        using var fixture = new NativeSceneFixture(document, assets);
        var result = NativeSceneFixtures.Open(fixture, tiled: false).Acquire(new(
            new(WorldFrame.Origin, new(x, z), new(x + size, z + size), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(x, -64, z, x + size, 64, z + size), channels));
        Assert.True(result.Witness.CompleteForScope, string.Join("\n", result.Findings));
        return result.Scene!;
    }
}
