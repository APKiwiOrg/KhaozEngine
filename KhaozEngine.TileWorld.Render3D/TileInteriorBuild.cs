using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One interior build. It owns its lease, which the queue ends.</summary>
internal sealed record TileInteriorBuildInput(TileRendererLease Lease, ITileMeshGeometry Meshes, InteriorWindow Window,
    InteriorHeightField? Applied, TileInteriorTexels Spare);

/// <summary>A null field means that the applied one is still right.</summary>
internal sealed record TileInteriorBuildOutput(InteriorHeightField? Field, IReadOnlyList<string> Issues);

/// <summary>The texel buffer of the last build that published nothing, so that the next one allocates none.</summary>
internal sealed class TileInteriorTexels
{
    byte[]? _spare;

    internal byte[] Take(int length) =>
        Interlocked.Exchange(ref _spare, null) is { } spare && spare.Length == length ? spare : new byte[length];

    internal void Keep(byte[]? spare) => Volatile.Write(ref _spare, spare);
}

/// <summary>Makes an interior field from a leased version, off the thread that owns the document.</summary>
internal static class TileInteriorBuild
{
    internal static TileInteriorBuildOutput Run(TileInteriorBuildInput input)
    {
        InteriorWindow window = input.Window;
        string[] names = TileInteriorNative.MeshNames(input.Lease);
        // The source is asked again in every build, because a file can be exported again without an edit.
        var meshes = new ClearanceMesh?[names.Length];
        var errors = new string?[names.Length];
        for (int i = 0; i < names.Length; i++) meshes[i] = Load(input.Meshes, names[i], out errors[i]);

        byte[] texels = input.Spare.Take(checked(window.Cells * window.Cells * 4));
        TileInteriorNativeField built = TileInteriorNative.Build(input.Lease, window, meshes, texels);
        var issues = new string[built.Issues.Length];
        for (int i = 0; i < issues.Length; i++) issues[i] = Line(built, built.Issues[i], window, names, errors);
        if (Same(input.Applied, window, built, texels))
        {
            input.Spare.Keep(texels);
            return new TileInteriorBuildOutput(null, issues);
        }
        return new TileInteriorBuildOutput(new InteriorHeightField(window, built.Encoding, texels, built.MergedCells,
            built.OutOfRangeCells), issues);
    }

    static bool Same(InteriorHeightField? applied, InteriorWindow window, in TileInteriorNativeField built,
        ReadOnlySpan<byte> texels) =>
        applied is not null && applied.Window == window && applied.BaseY == built.Encoding.BaseY
        && applied.StepY == built.Encoding.StepY && applied.MergedCells == built.MergedCells
        && applied.OutOfRangeCells == built.OutOfRangeCells && applied.Texels.Span.SequenceEqual(texels);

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

    // The lines of TileWorldInteriors.Collect, with one for each room that is left out.
    static string Line(in TileInteriorNativeField built, in khaoz_producers_interior_issue issue,
        InteriorWindow window, string[] names, string?[] errors)
    {
        string key = built.Text.Substring((int)issue.archetype.offset, (int)issue.archetype.count);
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
                    $"interior.step: source height range {issue.highest - issue.lowest:0.###} m needs step {built.Encoding.StepY:0.######} m");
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
