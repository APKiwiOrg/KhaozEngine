using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesObjects
{
    internal static MapScenesWriter Placements(string map, MapScopedScene scene)
    {
        var writer = new MapScenesWriter();
        writer.Add(scene.Placements.Count);
        writer.EndRow();
        foreach (var placement in scene.Placements)
        {
            writer.Add(placement);
            writer.EndRow();
        }

        Vector3[] observers = map switch
        {
            "cave" => [new(4, 11.5f, 4), new(4, 7, 4)],
            "rooms" => [new(0, 1, 1), new(0, 3, 1), new(3, 3, 2)],
            "shore" => [new(2.5f, 2, .5f), new(2.5f, 3.5f, .5f)],
            _ => [],
        };
        MapRoofMode[] modes = Enum.GetValues<MapRoofMode>();
        writer.Add(observers.Length * modes.Length);
        writer.EndRow();
        foreach (var position in observers)
            foreach (var mode in modes)
            {
                var result = MapRoofPolicy.Evaluate(scene, new(WorldFrame.Origin, position), mode);
                writer.Add(position);
                writer.Add((int)mode);
                writer.Add((int)result.Status);
                writer.Add(result.SpaceId);
                writer.Add(result.Roofs.Count);
                writer.EndRow();
                foreach (var roof in result.Roofs)
                {
                    writer.Add(roof.RoofPlacementId);
                    writer.Add(roof.ColourVisible);
                    writer.Add(roof.CastShadows);
                    writer.Add(roof.CameraBoomBlocks);
                    writer.Add(roof.SkyPickingBlocks);
                    writer.EndRow();
                }
            }
        return writer;
    }

    internal static IEnumerable<(string Part, MapScenesWriter Writer)> Plants(MapSceneSource source, MapScopedScene scene)
    {
        if (scene.CapturedFoliage is not { Layers.Count: > 0 } foliage) yield break;
        var captured = MapFoliageGenerationContext.CaptureWindow(source, scene.Scope);
        var context = captured.Context ?? throw new InvalidOperationException($"Cannot capture foliage for {source.SourceGeneration}: {captured.Status}");
        foreach (var layer in foliage.Layers)
            foreach (MapFoliageChunkKey chunk in context.ChunksFor(layer.Id))
            {
                var decisions = new List<MapFoliageDecision>();
                MapFoliageSampleBatch batch = MapFoliageDistribution.Generate(context, layer.Id, chunk, observe: decisions.Add);
                if (batch.Status != MapFoliageStatus.Complete)
                    throw new InvalidOperationException($"Cannot generate {layer.Id} chunk ({chunk.X}, {chunk.Z}): {batch.Status}");
                var writer = new MapScenesWriter();
                writer.Add(layer.Id);
                writer.Add(chunk.X);
                writer.Add(chunk.Z);
                writer.Add((int)batch.Status);
                writer.Add(batch.DependencyDigest);
                writer.Add(decisions.Count);
                writer.Add(batch.Samples.Count);
                writer.EndRow();
                foreach (var decision in decisions)
                {
                    WriteAddress(writer, decision.Address);
                    writer.Add(decision.OccupiedSpaceId);
                    writer.Add((int)decision.Reason);
                    writer.Add((int)decision.Distribution.Kind);
                    writer.EndRow();
                }
                foreach (var sample in batch.Samples)
                    WritePlant(writer, sample);
                yield return (FormattableString.Invariant($"{layer.Id}/{chunk.X}/{chunk.Z}"), writer);
            }
    }

    static void WritePlant(MapScenesWriter writer, MapFoliageSample sample)
    {
        WriteAddress(writer, sample.Key.Address);
        writer.Add(sample.Key.DistributionVersion);
        writer.Add(sample.Key.Policy.Id);
        writer.Add(sample.Key.Policy.Version);
        writer.Add(sample.Key.Policy.NormalBoundaryHeight);
        writer.Add(sample.OccupiedSpaceId);
        writer.Add(sample.AssetId);
        writer.Add(sample.Face.HasValue);
        if (sample.Face is { } face) writer.Add(face);
        writer.Add(sample.VisibleMaterial);
        writer.Add(sample.MaterialResourceIds.Count);
        foreach (string material in sample.MaterialResourceIds) writer.Add(material);
        writer.Add(sample.Position);
        writer.Add(sample.Orientation.X);
        writer.Add(sample.Orientation.Y);
        writer.Add(sample.Orientation.Z);
        writer.Add(sample.Orientation.W);
        writer.Add(sample.Scale);
        writer.Add(sample.ThinningRank);
        Matrix4x4 m = sample.Transform;
        writer.Add(m.M11); writer.Add(m.M12); writer.Add(m.M13); writer.Add(m.M14);
        writer.Add(m.M21); writer.Add(m.M22); writer.Add(m.M23); writer.Add(m.M24);
        writer.Add(m.M31); writer.Add(m.M32); writer.Add(m.M33); writer.Add(m.M34);
        writer.Add(m.M41); writer.Add(m.M42); writer.Add(m.M43); writer.Add(m.M44);
        writer.EndRow();
    }

    static void WriteAddress(MapScenesWriter writer, MapFoliageAddress address)
    {
        writer.Add(address.LayerId);
        writer.Add(address.SupportOwnerId);
        writer.Add(address.X);
        writer.Add(address.Z);
    }
}
