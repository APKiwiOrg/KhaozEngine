using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesProducts
{
    internal static MapScenesWriter Acquisition(MapSceneSource source, MapScopedSceneResult result)
    {
        var writer = new MapScenesWriter();
        writer.Add((int)result.Status);
        writer.Add(result.Witness.ScopeDigest);
        writer.Add(result.Witness.CompleteForScope);
        writer.Add(result.Witness.WholeWorldComplete);
        writer.Add(result.Witness.Required.Count);
        writer.Add(result.Witness.Present.Count);
        writer.Add(result.Witness.KnownEmpty.Count);
        writer.Add(result.Witness.Unavailable.Count);
        writer.EndRow();
        Rows("required", result.Witness.Required);
        Rows("present", result.Witness.Present);
        Rows("known-empty", result.Witness.KnownEmpty);
        Rows("unavailable", result.Witness.Unavailable);
        return writer;

        void Rows(string kind, IReadOnlyList<MapSceneResourceKey> keys)
        {
            foreach (var key in keys)
            {
                writer.Add(kind);
                writer.Add(key.Kind);
                writer.Add(key.Id);
                writer.Add(source.Data.MetadataByKey.TryGetValue(key, out var row) ? row.Digest : null);
                writer.EndRow();
            }
        }
    }

    internal static IEnumerable<(string Key, MapScenesWriter Writer)> Faces(MapScopedScene scene)
    {
        var view = scene.SurfaceView;
        foreach (var read in view.Witness.Present)
        {
            // A paint surface has no faces of its own.
            if (view.Surfaces.Any(s => s.Id == read.Key.SurfaceId && s.Role == MapSurfaceRole.PaintOverride)) continue;
            MapCompiledPatch patch = MapEffectiveGeometry.Patch(view, read.Key);
            using var ownership = patch.PreparationOwnership;
            var writer = new MapScenesWriter();
            writer.Add(patch.Key);
            writer.Add((int)patch.Role);
            Anchor(writer, patch.Anchor);
            writer.Add(patch.ExactVertices.Count);
            writer.Add(patch.Faces.Count);
            writer.Add(patch.Paint.Count);
            writer.EndRow();
            for (int i = 0; i < patch.ExactVertices.Count; i++)
            {
                var id = patch.VertexIds[i];
                writer.Add(id.SurfaceId);
                writer.Add(id.Address.X);
                writer.Add(id.Address.Z);
                writer.Add(id.Address.Denominator);
                writer.Add(patch.ExactVertices[i]);
                writer.Add(patch.Offsets[i]);
                writer.EndRow();
            }
            foreach (var face in patch.Faces)
            {
                Face(writer, face);
                writer.EndRow();
            }
            foreach (var paint in patch.Paint)
            {
                writer.Add(paint.Face);
                writer.Add(paint.Underlay);
                writer.Add(paint.Overlay);
                writer.Add(paint.OverlayCovers);
                writer.Add(paint.Feather);
                writer.EndRow();
            }
            yield return (PatchId(patch.Key), writer);
        }

        foreach (MapWallStrip wall in view.Witness.Present.SelectMany(read => view.RecordsIn(read.Key)).OfType<MapWallStrip>())
        {
            MapCompiledStrip strip = MapEffectiveGeometry.Strip(view, wall);
            using var ownership = strip.PreparationOwnership;
            var writer = new MapScenesWriter();
            Anchor(writer, strip.Anchor);
            writer.Add(strip.ExactVertices.Count);
            writer.Add(strip.Faces.Count);
            writer.EndRow();
            for (int i = 0; i < strip.ExactVertices.Count; i++)
            {
                writer.Add(strip.ExactVertices[i]);
                writer.Add(strip.Offsets[i]);
                writer.EndRow();
            }
            foreach (var face in strip.Faces)
            {
                Face(writer, face);
                writer.EndRow();
            }
            yield return ("wall/" + strip.StripId, writer);
        }
    }

    internal static string PatchId(MapPatchKey key) => FormattableString.Invariant($"{key.SurfaceId}/{key.SlotX}/{key.SlotZ}");

    internal static IEnumerable<(string Key, MapScenesWriter Writer)> Water(MapScopedScene scene)
    {
        using var water = MapWaterScopedCompiler.Compile(scene);
        var status = new MapScenesWriter();
        status.Add((int)water.Status);
        status.Add(water.Cells.Count);
        status.EndRow();
        yield return ("status", status);

        foreach (var cell in water.Cells)
        {
            var writer = new MapScenesWriter();
            var key = cell.Key;
            writer.Add(key.BodyId);
            writer.Add(key.SpaceId);
            writer.Add(key.FragmentId);
            writer.Add(key.StorageOwner.X);
            writer.Add(key.StorageOwner.Z);
            writer.Add(key.X);
            writer.Add(key.Z);
            writer.Add(key.GeometryPolicy);
            writer.Add(cell.SurfaceY);
            writer.Add(cell.Medium.Key);
            writer.Add((int)cell.Medium.Kind);
            writer.Add(cell.Medium.WadeSpeedScale);
            writer.Add(cell.RenderMaterial);
            writer.Add(cell.PayloadDigest);
            writer.Add(cell.Regions.Count);
            writer.EndRow();
            foreach (var region in cell.Regions)
            {
                writer.Add(region.SpaceId);
                writer.Add((int)region.Kind);
                writer.Add(region.Fragment);
                writer.Add(region.Triangles.Count);
                writer.EndRow();
                foreach (var triangle in region.Triangles)
                {
                    writer.Add(triangle.A);
                    writer.Add(triangle.B);
                    writer.Add(triangle.C);
                    writer.EndRow();
                }
            }
            yield return (MapWaterScopedCompiler.CellId(key), writer);
        }
    }

    static void Anchor(MapScenesWriter writer, MapSubmissionAnchor anchor)
    {
        writer.Add(anchor.X);
        writer.Add(anchor.Y);
        writer.Add(anchor.Z);
    }

    static void Face(MapScenesWriter writer, MapCompiledFace face)
    {
        writer.Add(face.Key);
        writer.Add((int)face.Role);
        writer.Add(face.A);
        writer.Add(face.B);
        writer.Add(face.C);
        writer.Add(face.Normal);
    }
}
