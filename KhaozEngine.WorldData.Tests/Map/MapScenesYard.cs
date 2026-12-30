using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Prefabs;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The invented village with changed, removed and unpacked buildings and the records the other maps lack.</summary>
internal static class MapScenesYard
{
    internal static (MapDocument Document, MapAssetClosure Assets, IMapAssetSource Source) Build()
    {
        var village = PrefabFixtures.Village();
        MapAssetClosure assets = village.Assets;
        MapDocument document = ChangeBuildings(village.Document, assets);
        document.Id = "yard";
        document.TileSize = 16;
        document.Bounds = new() { MinX = -8, MinZ = -32, MaxX = 72, MaxZ = 0 };
        document.PlayableBounds = new() { MinX = -4, MinZ = -32, MaxX = 40, MaxZ = 0 };
        var exterior = new MapRecordRef("exterior", new("exterior", 0, 0));
        Ledge(document.Surfaces, exterior);
        Cells(document.Surfaces.Patches[exterior.Anchor]);
        Annotations(document);
        document.Foliage = new(1, [Plants()]);
        MapScenesBuilder.Seal(document);
        return (document, assets, new Captured(assets));
    }

    static MapDocument ChangeBuildings(MapDocument document, MapAssetClosure assets)
    {
        void Edit(MapPrefabEdit edit) => document = MapPrefabEdits.Prepare(document, assets, edit).After;
        Edit(new MapSetPrefabOverride("a", new MapPrefabRemoveOverride(new(MapPrefabChildKind.Light, "lamp"))));
        Edit(new MapSetPrefabOverride("tower", new MapPrefabPlacementOverride(Placement("item"), null, "roof", null)));
        Edit(new MapSetPrefabOverride("tower", new MapPrefabTransformOverride(Placement("doorway"), new(new(1, 0, -.5f), .25f, 1))));
        Edit(new MapRemovePrefab("canopy"));
        Edit(new MapUnpackPrefab("b"));
        Edit(new MapUnpackPrefab("bath"));
        return document;
    }

    // Two patches that share the corners at x = 0 under one owner, an indoor span and an outline stored beside its slot.
    static void Ledge(MapSurfaceSet surfaces, MapRecordRef parent)
    {
        const string id = "ledge";
        surfaces.Refs.Add(new MapSurfaceRef(id, MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.LegacyTileWorld, null, new MapIndoorSpan("porch", parent, 0, 300, ["porch"]), ""));
        var west = MixedResolutionFixtures.Patch(new(id, -1, 0), 4, 4, (_, _) => 0);
        west.CellMinX = 60;
        var east = MixedResolutionFixtures.Patch(new(id, 0, 0), 4, 4, (_, _) => 0);
        west.Presence[0] = east.Presence[0] = 0xFFFF;
        for (int z = 0; z <= 4; z++)
            east.CornerDependencies.Add(new(0, z, new(west.Key, MapLatticeAddress.Corner(0, z))));
        east.Records.Add(new MapSpaceFootprint("beside-outline", parent, west.Key, [60, 61, 124, 125],
            new(MapBoundKind.SupportFloor, id, null), new(MapBoundKind.OpenTop, null, null)));
        // Only a LegacyTileWorld surface may hide a cell.
        east.Cells[5] = east.Cells[5] with { Flags = MapCellFlags.NoDraw };
        east.Cells[6] = east.Cells[6] with { Flags = MapCellFlags.LegacyBridge };
        surfaces.Patches.Add(west.Key, west);
        surfaces.Patches.Add(east.Key, east);
    }

    static void Cells(MapSurfacePatch patch)
    {
        MapSurfaceCell Cell(ushort overlay, MapOverlayCut cut, byte rotation, MapCellFlags flags,
            MapCellTopology topology = MapCellTopology.Auto) => new(1, overlay, cut, rotation, flags, topology);
        patch.Cells[0] = Cell(2, MapOverlayCut.DiagonalHalf, 1, MapCellFlags.None);
        patch.Cells[1] = Cell(0, MapOverlayCut.DiagonalHalf, 2, MapCellFlags.None);
        patch.Cells[2] = Cell(3, MapOverlayCut.CornerQuarter, 1, MapCellFlags.FeatherOverlay);
        patch.Cells[3] = Cell(3, MapOverlayCut.CornerThreeQuarter, 3, MapCellFlags.Blocked);
        patch.Cells[4] = Cell(0, MapOverlayCut.Full, 0, MapCellFlags.Indoor);
        patch.Cells[5] = Cell(0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.ForceNwSe);
    }

    static void Annotations(MapDocument document)
    {
        var intent = document.BuildingIntent!;
        var room = new MapSupportBinding(MapSupportBindingKind.Space, null, "a/room", .5f, 1, 2);
        document.BuildingIntent = new(intent.PayloadVersion, intent.RoofLinks, intent.RoofGroups,
            [.. intent.Lights,
                new(1, "beacon", null, new(30, 3, -20), Vector3.One, 1, 6, true),
                new(1, "sconce", World(MapPrefabChildKind.Placement, "a/roof"), new(3, 2, -4), new(1, .5f, .25f), 2, 3, false)],
            [.. intent.Markers,
                MapMarkerHeights.Apply(new(1, "well", "Well", new(8, 0, -12), 1, "landmark", true, ["water"]), new(.5f, null)),
                MapMarkerHeights.Apply(new(1, "hearth", "Hearth", new(3.25f, 0, -4), 0, "landmark", true, []), new(null, room))])
        { Roofs = intent.Roofs, Storeys = intent.Storeys };
        document.Placements.Add(new MapPlacement
        {
            Id = "crate", AssetId = "item", Kind = "item", X = 3, Z = -4.25f, Scale = 1, SupportBinding = room,
            NumericId = ++document.NumericIdHighWaterMark,
        });
        document.Placements.Add(new MapPlacement
        {
            Id = "post", AssetId = "item", Kind = "item", X = -2, Y = 0, Z = -2, Scale = 1,
            NumericId = ++document.NumericIdHighWaterMark,
        });
        document.Spawns.Add(new MapSpawn { Id = "rat", ArchetypeId = "rat", X = 5.5f, Z = -12 });
        document.PlayerSpawns.Add(new MapPlayerSpawn { Id = "gate", X = 1.5f, Z = -1.5f });
        document.Regions.Add(new MapRegion
        {
            Name = "green", Tags = ["safe"], Shape = new RectShapeDoc { MinX = 0, MinZ = -16, MaxX = 16, MaxZ = 0 },
        });
        document.Regions.Add(new MapRegion
        {
            Name = "pond", Shape = new DiscShapeDoc { CenterX = -2, CenterZ = -20, Radius = 4 },
        });
    }

    static MapFoliageLayer Plants()
    {
        var support = new MapSupportBinding(MapSupportBindingKind.Surface, "ledge", null, null, null, null);
        var density = new byte[MapFoliageChunk.ByteLength];
        for (int z = 0; z < 16; z++) Array.Fill(density, (byte)255, z * MapFoliageChunk.Size, 8);
        return new(1, "moss", support, -4, -4, .25f, 32, 16, MapRowDirection.PositiveZ, 23, .5f, .8f, 1.4f, -.01f,
            [new("item", 1)], [1], [new(1, "pool-material", MapFoliageMaterialKind.Ordinary)], new("legacy-tile", 1, 0),
            false, false, 0, 0, [new("ledge", 0)], [], [], [], [new MapFoliageChunk(new(0, 0), density)]);
    }

    static MapPrefabChildKey Placement(string id) => new(MapPrefabChildKind.Placement, id);

    static MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);

    sealed class Captured(MapAssetClosure assets) : IMapAssetSource
    {
        readonly Dictionary<string, byte[]> _bytes = assets.CapturedResources
            .ToDictionary(r => r.Reference.Id, r => r.Bytes.ToArray(), StringComparer.Ordinal);
        public ReadOnlyMemory<byte> Read(MapAssetRef reference) => _bytes[reference.Id];
    }
}
