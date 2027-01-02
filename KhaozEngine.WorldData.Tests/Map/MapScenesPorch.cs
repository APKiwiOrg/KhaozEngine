using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Prefabs;
using static KhaozEngine.Tests.WorldData.MapScenes.MapScenesWalledTower;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The walled tower with what stands beyond the boxes of all its floors: a wall on each side, stairs that only one of these walls carries, and the ring of its upper room.
/// A longer wall begins on its floor and runs on, and an awning leans beside it. They are stored with the floor of the tower or with its other walls.</summary>
internal static class MapScenesPorch
{
    internal const string South = "south", East = "east", North = "north", West = "west", Long = "long-wall", Awning = "awning", Stairs = "stairs-outside", Shed = "upper-domain";

    internal static (MapDocument Document, MapAssetClosure Assets) Build(bool unpacked, bool withTheFloor)
    {
        var at = new MapPatchKey(withTheFloor ? "floor" : Store, 0, 0);
        return MapScenesWalledTower.Build(unpacked, assets =>
        [
            .. Strip(South, at, (0, -4), (4, -4)), .. Strip(East, at, (8, 0), (8, 4)), .. Strip(North, at, (0, 8), (4, 8)), .. Strip(West, at, (-4, 0), (-4, 4)),
            .. Strip(Long, at, (2, 3), (13, 3)), .. Strip(Awning, at, (10, -8), (14, -8), lean: 6), Link(Stairs, at, "geometryOwners", new MapRecordRef(South, at)), Away(assets.GetPrefab("tower")),
        ]);
    }

    /// <summary>The ring of the upper room, six metres beside the tower.</summary>
    static MapPrefabRecordChild Away(MapPrefabAsset tower)
    {
        var ring = (MapPrefabRecordChild)tower.Children.Single(c => c.Key == new MapPrefabChildKey(MapPrefabChildKind.Record, Shed));
        var domain = (MapPrismDomain)ring.Value;
        return ring with { Value = domain with { Footprint = domain.Footprint with { Rects = [new(-8, 1, -6, 3)] } } };
    }

    internal static IReadOnlyList<string> All { get; } = [South, East, North, West, Long, Awning, Stairs, Shed];

    /// <summary>What a window of half a metre holds of it when it stands on this point of the tower. The stairs bring the ring of the room that they name.
    /// The building lists a record by its box, and the one of the long wall is wide, because the tower is turned.</summary>
    internal static IReadOnlyList<(string Name, float X, float Z, string[] Holds)> Places { get; } =
    [
        (South, 2, -4, [South, Stairs, Shed]), (East, 8, 1, [East, Long]), (North, 2, 8, [North]), (West, -4, 2, [West]), ("far-end-of-" + Long, 12.5f, 3, [Long]), ("between-the-lines-of-" + Awning, 12, -5, [Awning]), (Shed, -7, 2, [Shed]),
    ];

    /// <summary>A window around a point of the tower, as the yard has turned, moved and scaled it.</summary>
    internal static MapSceneScope At(float x, float z, float half = .25f)
    {
        var (px, pz) = Real(x, z);
        return MapScenesWindow.Create(px - half, pz - half, px + half, pz + half);
    }

    /// <summary>A window that the box of no building reaches, so nothing of the tower is read.</summary>
    internal static MapSceneScope BesideEverything => At(10, 18);

    /// <summary>The smallest window that holds a point of the tower and the middle of its floor.</summary>
    internal static MapSceneScope AndTheFloor(float x, float z)
    {
        var ((ax, az), (bx, bz)) = (Real(x, z), Real(2, 2));
        return MapScenesWindow.Create(MathF.Min(ax, bx), MathF.Min(az, bz), MathF.Max(ax, bx), MathF.Max(az, bz));
    }

    static readonly Lazy<MapPrefabInstance> Tower = new(() => MapScenesBuilder.Build("yard").Document.Prefabs!.Instances.Single(i => i.Id == "tower"));

    // The rows of a floor run against the z axis of the world.
    internal static (float X, float Z) Real(float x, float row)
    {
        float z = -row;
        MapTransform pose = Tower.Value.Transform;
        var (sin, cos) = MathF.SinCos(pose.YawRadians);
        return (pose.Position.X + pose.Scale * (cos * x + sin * z), pose.Position.Z + pose.Scale * (cos * z - sin * x));
    }
}
