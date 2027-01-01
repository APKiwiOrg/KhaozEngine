using System;
using System.Collections.Generic;
using System.Globalization;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One interior build. It owns its lease, which the queue ends.</summary>
internal sealed record TileInteriorBuildInput(TileRendererLease Lease, ITileMeshGeometry Meshes, InteriorWindow Window,
    InteriorHeightField? Applied);

/// <summary>A null field means that the applied one is still right.</summary>
internal sealed record TileInteriorBuildOutput(InteriorHeightField? Field, IReadOnlyList<string> Issues);

/// <summary>Makes an interior field from a leased version, off the thread that owns the document.</summary>
internal static unsafe class TileInteriorBuild
{
    /// <summary>The largest cell no wider than 25 cm that divides an authored tile pitch.</summary>
    internal static float CellSizeFor(float tileSize)
    {
        if (!float.IsFinite(tileSize) || tileSize <= 0f) throw new ArgumentOutOfRangeException(nameof(tileSize));
        // Preserve the authored decimal pitch, so 1.2 / 5 rounds to 0.24 rather than the next float.
        double size = double.Parse(tileSize.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return (float)(size / Math.Ceiling(size / 0.25d));
    }

    internal static TileInteriorBuildOutput Run(TileInteriorBuildInput input)
    {
        InteriorWindow window = input.Window;
        khaoz_producers_interior_meshes_result collected = TileInteriorNative.Collect(input.Lease);
        using var interiors = new NativeProducerResult(collected.token);
        string[] names = TileInteriorNative.MeshNames(interiors, collected);
        // The source is asked again in every build, because a file can be exported again without an edit.
        var meshes = new ClearanceMesh?[names.Length];
        var errors = new string?[names.Length];
        for (int i = 0; i < names.Length; i++) meshes[i] = Load(input.Meshes, names[i], out errors[i]);

        khaoz_producers_tile_interiors_result built = TileInteriorNative.Build(interiors, window, meshes);
        using var field = new NativeProducerResult(built.token);
        ReadOnlySpan<byte> texels = field.Rows(built.texels, built.texel_bytes);
        ReadOnlySpan<char> text = field.Rows((char*)built.text, built.text_count);
        ReadOnlySpan<khaoz_producers_interior_issue> rows = field.Rows(built.issues, built.issue_count);
        var issues = new string[rows.Length];
        for (int i = 0; i < issues.Length; i++) issues[i] = Line(built.step_y, rows[i], text, window, names, errors);
        return Same(input.Applied, window, built, texels)
            ? new TileInteriorBuildOutput(null, issues)
            : new TileInteriorBuildOutput(new InteriorHeightField(window,
                new InteriorEncoding(built.base_y, built.step_y), texels.ToArray(), built.merged_cells,
                built.out_of_range_cells), issues);
    }

    static bool Same(InteriorHeightField? applied, InteriorWindow window, in khaoz_producers_tile_interiors_result built,
        ReadOnlySpan<byte> texels) =>
        applied is not null && applied.Window == window && applied.BaseY == built.base_y
        && applied.StepY == built.step_y && applied.MergedCells == built.merged_cells
        && applied.OutOfRangeCells == built.out_of_range_cells && applied.Texels.Span.SequenceEqual(texels);

    static ClearanceMesh? Load(ITileMeshGeometry meshes, string meshRef, out string? error)
    {
        if (string.IsNullOrWhiteSpace(meshRef))
        {
            error = "the archetype has no meshRef";
            return null;
        }
        try
        {
            if (!meshes.TryLoad(meshRef, out ClearanceMesh? mesh, out error))
            {
                error ??= "the mesh source could not read the mesh";
                return null;
            }
            error = mesh is null ? "the mesh source reported success but returned no mesh" : null;
            return mesh;
        }
        catch (ArgumentException e)
        {
            error = e.Message;
            return null;
        }
    }

    static string Line(float step, in khaoz_producers_interior_issue issue, ReadOnlySpan<char> text,
        InteriorWindow window, string[] names, string?[] errors)
    {
        string key = new(text.Slice((int)issue.archetype.offset, (int)issue.archetype.count));
        string subject = $"{key} #{issue.object_id} at ({issue.x}, {issue.z}) plane {issue.plane}";
        switch (issue.kind)
        {
            case KHAOZ_PRODUCERS_INTERIOR_DIAGONAL_WALL:
                return $"interior.diagonal-wall: {subject}: diagonal boundary tile is excluded from the interior";
            case KHAOZ_PRODUCERS_INTERIOR_WALL_INNER_EDGE:
                return $"interior.wall-inner-edge: {subject}: wall is on an inner boundary edge, tile is excluded from the interior";
            case KHAOZ_PRODUCERS_INTERIOR_ROOF_MESH:
                string error = errors[issue.mesh] ?? RoofFault(issue.reason, window);
                return $"interior.roof-mesh: {subject}: mesh '{names[issue.mesh]}' cannot be read: {error}";
            case KHAOZ_PRODUCERS_INTERIOR_STEP:
                return string.Create(CultureInfo.InvariantCulture,
                    $"interior.step: source height range {issue.highest - issue.lowest:0.###} m needs step {step:0.######} m");
            default:
                string why = issue.reason == KHAOZ_PRODUCERS_ROOM_FLAT ? "two equal sides" : "its ceiling below its floor";
                return $"interior.room: the room of tiles ({issue.x}, {issue.z}) to ({issue.x + (long)issue.width - 1}, "
                    + $"{issue.z + (long)issue.height - 1}) on planes {issue.plane} to {issue.top_plane} has {why} "
                    + "and is left out";
        }
    }

    static string RoofFault(uint reason, InteriorWindow window)
    {
        if (reason == KHAOZ_PRODUCERS_ROOF_PITCH)
            try { ClearanceMesh.RequireSamplePitch(window.CellSize / 2f, "pitch"); }
            catch (ArgumentException e) { return e.Message; }
        return reason switch
        {
            KHAOZ_PRODUCERS_ROOF_NOT_FINITE => "the roof transform places a triangle that is not finite",
            KHAOZ_PRODUCERS_ROOF_TOO_MANY_SAMPLES => "the mesh has too many samples",
            _ => "the mesh is refused",
        };
    }
}
