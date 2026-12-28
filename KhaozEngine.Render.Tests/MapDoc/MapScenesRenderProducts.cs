using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.WorldData.MapScenes;

namespace KhaozEngine.Tests.Render.MapDoc;

internal static class MapScenesRenderProducts
{
    internal static IEnumerable<MapScenesPart> Measure(MapScopedScene scene, MapAssetClosure assets)
    {
        foreach (var cell in Cells(scene)) yield return cell;

        var proofs = MapRenderExtentValidator.Validate(assets, [], new(new())).Proofs
            ?? throw new InvalidOperationException("Cannot prepare material-only extent proofs.");
        var loaded = MapPreparedInputLease.LoadSelected(assets, [], ["water-material"], proofs, new(new()));
        using var input = loaded.Input ?? throw new InvalidOperationException($"Cannot load terrain material: {loaded.Status}");
        using var terrain = NativeMapTerrain.Prepare(scene, input, new Dictionary<ushort, string>
        {
            [0] = "water-material",
            [1] = "water-material",
        });
        var stamp = new MapResourceStamp(assets.Hash, scene.Witness.SourceGeneration, scene.Witness.ScopeDigest, "public-map-scenes/1", 1);
        var recorder = new MapDrawRecorder();
        terrain.Register(stamp, recorder);
        foreach (var resource in recorder.Snapshot().Resources)
        {
            var payload = (MapTerrainResource)resource.Payload;
            var writer = Mesh(resource, payload.BorrowMesh);
            foreach (var face in payload.FaceKeys)
            {
                writer.Add(face);
                writer.EndRow();
            }
            foreach (var layer in payload.Materials.Layers)
            {
                writer.Add(layer.MaterialId);
                writer.Add(layer.ResourceId);
                Vector(writer, layer.Tint);
                writer.Add(layer.TilesPerMetre);
                writer.EndRow();
            }
            yield return MapScenesPart.Trace("terrain-mesh", Id(resource.Reference.Key), writer);
        }

        if (scene.Water is null) yield break;
        using var water = MapWaterScopedCompiler.Compile(scene);
        var look = new WaterLook { SwellAmplitude = 0, WaveSource = WaterWaveSource.Procedural };
        using var rendered = NativeMapWater.Prepare(water, look, new WaterSettings());
        var waterRecorder = new MapDrawRecorder();
        rendered.Register(stamp, waterRecorder);
        foreach (var resource in waterRecorder.Snapshot().Resources)
        {
            var payload = (MapWaterResource)resource.Payload;
            var writer = Mesh(resource, payload.BorrowMesh);
            writer.Add(Convert.ToHexStringLower(payload.BorrowClipData.Span));
            writer.EndRow();
            yield return MapScenesPart.Trace("water-mesh", Id(resource.Reference.Key), writer);
        }
    }

    static IEnumerable<MapScenesPart> Cells(MapScopedScene scene)
    {
        var policy = new MapPlacementPolicy([new("buildings", new HashSet<string> { "tree" }, [], 0, 64, 32, 2, 0, true)], 64);
        var result = MapPlacementRouting.Create(scene, policy, new HashSet<string>());
        var routing = result.Routing ?? throw new InvalidOperationException($"Cannot route placements: {result.Status}");
        using var inventory = MapPlacementCellInventory.Capture(scene, routing);
        var count = new MapScenesWriter();
        count.Add(inventory.Cells.Count);
        count.EndRow();
        yield return MapScenesPart.Trace("placement-cells", "count", count);
        foreach (var cell in inventory.Cells)
        {
            var key = cell.Key;
            var writer = new MapScenesWriter();
            writer.Add(key.LayerId);
            writer.Add(key.X);
            writer.Add(key.Z);
            writer.Add(key.Plane);
            writer.Add(key.Cohort);
            Bounds(writer, MapPlacementCells.Coverage(key, scene.Source.Data.TileSize));
            writer.Add(cell.Members.Count);
            writer.EndRow();
            foreach (var placement in cell.Members)
            {
                writer.Add(placement);
                writer.Add(cell.RoofIds.Contains(placement.PlacementId));
                var pose = NativeMapPlacements.Pose(cell.Scene, placement);
                writer.Add(pose.X);
                writer.Add(pose.Y);
                writer.Add(pose.Z);
                writer.Add(pose.YawRadians);
                writer.Add(pose.Scale);
                writer.EndRow();
            }
            yield return MapScenesPart.Trace("placement-cells",
                FormattableString.Invariant($"{key.LayerId}/{key.X}/{key.Z}/{key.Plane}/{key.Cohort}"), writer);
        }
    }

    static MapScenesWriter Mesh(MapPreparedResource resource, GltfMesh mesh)
    {
        var writer = new MapScenesWriter();
        writer.Add(resource.Reference.Key.OwnerId);
        writer.Add(resource.Reference.Key.PartId);
        writer.Add(resource.Reference.Key.Lod);
        Bounds(writer, resource.Bounds);
        writer.Add(resource.PayloadDigest);
        writer.Add(mesh.Vertices.Length);
        writer.Add(mesh.Indices32.Length);
        writer.EndRow();
        foreach (ModelVertex vertex in mesh.Vertices)
        {
            writer.Add(vertex.Position);
            writer.Add(vertex.Normal);
            Vector(writer, vertex.Color);
            writer.Add(vertex.Uv.X);
            writer.Add(vertex.Uv.Y);
            Vector(writer, vertex.Tangent);
            writer.EndRow();
        }
        foreach (uint index in mesh.Indices32)
        {
            writer.Add((long)index);
            writer.EndRow();
        }
        return writer;
    }

    static void Bounds(MapScenesWriter writer, MapBox3 bounds)
    {
        writer.Add(bounds.MinX); writer.Add(bounds.MinY); writer.Add(bounds.MinZ);
        writer.Add(bounds.MaxX); writer.Add(bounds.MaxY); writer.Add(bounds.MaxZ);
    }

    static void Vector(MapScenesWriter writer, Vector4 value)
    {
        writer.Add(value.X); writer.Add(value.Y); writer.Add(value.Z); writer.Add(value.W);
    }

    static string Id(MapRenderKey key) => FormattableString.Invariant($"{key.OwnerId}/{key.PartId}/{key.Lod}");
}
