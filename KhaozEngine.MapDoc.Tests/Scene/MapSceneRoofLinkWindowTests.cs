using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Interiors;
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

    /// <summary>A person stands in a hall of the map itself. The roof that this hall hides comes into the window later, and is hidden from its first frame.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoofThatComesIntoTheWindowAfterItsRoom_IsHiddenAtOnce(bool grouped)
    {
        var (document, assets) = PrefabFixtures.Village();
        var canopy = MapPrefabResolver.Expand(document, assets).BuildingIntent.Roofs.Single(r => r.Id.StartsWith("canopy/", StringComparison.Ordinal));
        var halls = FarRoomFixtures.Add(document, canopy.Id, 1);
        var link = grouped ? halls.RoofLinks[0] : halls.RoofLinks[0] with { Rooms = halls.RoofGroups[0].Rooms, Groups = [] };
        var intent = document.BuildingIntent!;
        document.BuildingIntent = new(1, [link], [.. intent.RoofGroups, .. grouped ? halls.RoofGroups : []], intent.Lights, intent.Markers)
        { Roofs = [.. intent.Roofs, .. halls.Roofs], Storeys = [.. intent.Storeys, .. halls.Storeys] };
        var room = Acquire(document, assets, new(65, -3), new(67, -1), MapSceneChannels.All);
        Assert.Empty(room.BuildingIntent.Roofs);
        Assert.Empty(Seen(room, 66));
        var both = Acquire(document, assets, new(21, -19), new(67, -1), MapSceneChannels.All);
        Assert.Equal([(canopy.Id, false)], Seen(both, 66).Where(r => r.Id == canopy.Id));
        Assert.Equal([(canopy.Id, true)], Seen(both, 64.5f).Where(r => r.Id == canopy.Id));
    }

    static (string Id, bool Visible)[] Seen(MapScopedScene scene, float x)
    {
        var prepared = MapRoofEvaluationBuffer.Prepare(scene);
        Assert.True(prepared.Buffer is not null, prepared.Detail);
        prepared.Buffer!.Evaluate(new(WorldFrame.Origin, new(x, 1, -2)), MapRoofMode.Auto);
        return [.. prepared.Buffer.Roofs.Select(r => (r.RoofPlacementId, r.ColourVisible))];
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
        return Acquire(document, assets, new(x, z), new(x + size, z + size), channels);
    }

    static MapScopedScene Acquire(MapDocument document, MapAssetClosure assets, Vector2 min, Vector2 max, MapSceneChannels channels)
    {
        using var fixture = new NativeSceneFixture(document, assets);
        var result = NativeSceneFixtures.Open(fixture, tiled: false).Acquire(new(
            new(WorldFrame.Origin, min, max, null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(min.X, -64, min.Y, max.X, 64, max.Y), channels));
        Assert.True(result.Witness.CompleteForScope, string.Join("\n", result.Findings));
        return result.Scene!;
    }
}
