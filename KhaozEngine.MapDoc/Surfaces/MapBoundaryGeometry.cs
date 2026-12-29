using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Surfaces;

public enum MapResolveStatus { Resolved, MissingGeometry, Invalid }
public sealed record MapChainResolution(MapResolveStatus Status, IReadOnlyList<MapExactPoint> Points, string? Detail)
{
    /// <summary>The original typed geometry refusal, when resolution caught one.</summary>
    public MapDocumentFinding? Finding { get; init; }
    internal Exception? Cause { get; init; }
    internal MapResolveStatus? DetailStatus { get; init; }

    internal MapDocumentException Refuse(string message, MapRecordRef? reference = null,
        MapDocumentRefusal fallback = MapDocumentRefusal.SpaceChainUnresolved, MapResolveStatus? diagnosticStatus = null) =>
        Cause is MapDocumentException { Reason: not null } refusal ? refusal.WithSourceName(null, message, resolutionStatus: diagnosticStatus ?? DetailStatus) :
        Finding is { } finding ? MapDocumentRefusalFactory.FromFinding(
            finding with
            {
                ResolutionStatus = diagnosticStatus ?? DetailStatus ?? finding.ResolutionStatus,
                InvalidPrefixSuppressed = diagnosticStatus is null && finding.InvalidPrefixSuppressed
            }, message, Cause) :
        new(fallback, message) { RecordId = reference?.Id, Patch = reference?.Anchor, ResolutionStatus = diagnosticStatus ?? DetailStatus };
}

/// <summary>Resolves authored and source-edge chains without substituting missing geometry.</summary>
public static class MapBoundaryGeometry
{
    public static MapChainResolution ResolveChain(MapBoundaryChain chain, MapScopedSurfaces view)
        => ResolveChain(chain, view, null);

    internal static MapChainResolution ResolveChain(MapBoundaryChain chain, MapScopedSurfaces view,
        Func<MapPatchKey, MapBoundarySurface?>? preparedSource,
        Func<string, MapExactPoint, MapExactPoint>? worldPoint = null, MapBoundarySources? sources = null)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(view);
        try
        {
            if (!Enum.IsDefined(chain.Kind) || chain.Vertices.Count is < 2 or > 4097 ||
                (chain.Kind == MapChainKind.SurfaceEdge) != chain.SourcePatch.HasValue)
                return Failure(MapResolveStatus.Invalid, "invalid chain kind, source patch or vertex sequence", MapResolveStatus.Invalid);
            MapBoundarySurface? source = null;
            if (chain.SourcePatch is { } key)
            {
                string? detail = null;
                if (preparedSource is not null) source = preparedSource(key);
                else source = sources is null ? Read(key, view, out detail) : sources.Read(key, out detail);
                if (source is null) return Failure(MapResolveStatus.MissingGeometry, detail ?? $"unresolved surface patch '{key}'");
            }
            var points = new List<MapExactPoint>(chain.Vertices.Count);
            foreach (MapChainVertex vertex in chain.Vertices)
            {
                if ((chain.Kind == MapChainKind.Authored) != vertex.HeightUnits.HasValue)
                    return Failure(MapResolveStatus.Invalid, "chain height kind mismatch");
                if (source is not null)
                {
                    if (vertex.Vertex.SurfaceId != source.Surface.Id ||
                        !source.Vertices.TryGetValue(vertex.Vertex.Address, out MapExactPoint point))
                        return Failure(MapResolveStatus.Invalid, "chain source vertex is not a surface edge vertex");
                    points.Add(WorldPoint(vertex.Vertex.SurfaceId, point));
                }
                else
                {
                    MapSurfaceRef? surface = Surface(view, vertex.Vertex.SurfaceId);
                    if (surface is null) return Failure(MapResolveStatus.MissingGeometry, "unresolved chain surface");
                    MapExactXz xz = surface.Frame.WorldXz(vertex.Vertex.Address);
                    points.Add(WorldPoint(surface.Id, new(xz.X, surface.Frame.Metres(new(vertex.HeightUnits!.Value, 1)), xz.Z)));
                }
            }
            return new(MapResolveStatus.Resolved, points.AsReadOnly(), null);
        }
        catch (Exception error) when (error is MapExactOverflowException or OverflowException)
        {
            return Failure(MapResolveStatus.Invalid, "chain geometry is not representable") with
            {
                Finding = new(MapDocumentRefusal.GeometryNotRepresentable, "chain geometry is not representable")
                { RecordId = chain.Id, Operation = nameof(ResolveChain) },
                Cause = error
            };
        }
        catch (MapDocumentException error)
        {
            return Failure(MapResolveStatus.Invalid, error.Message) with { Finding = MapDocumentFinding.FromException(error), Cause = error };
        }

        MapExactPoint WorldPoint(string id, MapExactPoint point) =>
            worldPoint is null ? MapEffectiveGeometry.Point(view, id, point) : worldPoint(id, point);
    }

    static MapChainResolution Failure(MapResolveStatus status, string detail, MapResolveStatus? detailStatus = null) =>
        new(status, Array.Empty<MapExactPoint>(), detail) { DetailStatus = detailStatus };

    internal static MapSurfaceRef? Surface(MapScopedSurfaces view, string id) =>
        view.Surfaces.FirstOrDefault(surface => surface.Id == id);

    internal static MapBoundarySurface? Read(MapPatchKey key, MapScopedSurfaces view, out string? detail, bool compact = false)
    {
        MapSurfaceRef? surface = Surface(view, key.SurfaceId);
        if (!view.TryAcquiredPatch(key, out MapSurfacePatch? patch, out MapPatchStatus status) ||
            status != MapPatchStatus.Present || patch is null || surface is null)
        {
            detail = $"unresolved surface patch '{key}' ({status})";
            return null;
        }
        detail = null;
        return new(surface, patch, compact);
    }
}

/// <summary>Source vertices use the compiler's corner, legacy midpoint and subdivision operations.</summary>
internal sealed class MapBoundarySurface
{
    [ThreadStatic] static long t_patchWalks;

    internal static long ThreadPatchWalks => t_patchWalks;
    internal MapSurfaceRef Surface { get; }
    internal IReadOnlyDictionary<MapLatticeAddress, MapExactPoint> Vertices { get; }

    internal MapBoundarySurface(MapSurfaceRef surface, MapSurfacePatch patch, bool compact = false)
        : this(new MapValidatedSurfacePatch(surface, patch), compact: compact) { }

    internal MapBoundarySurface(MapValidatedSurfacePatch validated, MapSlotCellMask? mask = null, bool compact = false)
    {
        MapSurfaceRef surface = validated.Surface;
        MapSurfacePatch patch = validated.Patch;
        Surface = surface;
        var vertices = new Dictionary<MapLatticeAddress, MapExactPoint>();
        var builder = new MapSurfaceVertexBuilder(surface, patch, MapSurfaceCompiler.Anchor(surface, patch));
        var subdivisions = new int[patch.Cells.Length * 4];
        foreach (MapEdgeSubdivision edge in patch.EdgeSubdivisions)
            subdivisions[4 * (edge.CellZ * patch.Width + edge.CellX) + (int)edge.Edge] = edge.Segments;
        Span<MapLatticeTriangle> parents = stackalloc MapLatticeTriangle[4];
        Span<MapSurfaceVertex> boundary = stackalloc MapSurfaceVertex[MapSurfaceCompiler.MaxChildrenPerParent];
        t_patchWalks++;
        for (int z = 0; z < patch.Depth; z++)
            for (int x = 0; x < patch.Width; x++)
            {
                if (mask is not null && !mask.Contains((z + patch.CellMinZ) * 64 + x + patch.CellMinX)) continue;
                // Stored corners remain addressable even beside an authored hole.
                Add(builder.Point(x, z, MapLatticePoint.Sw));
                Add(builder.Point(x, z, MapLatticePoint.Se));
                Add(builder.Point(x, z, MapLatticePoint.Nw));
                Add(builder.Point(x, z, MapLatticePoint.Ne));
                if (!patch.IsPresent(x, z)) continue;
                int count = MapSurfaceCompiler.Describe(patch, x, z, parents);
                ReadOnlySpan<int> segments = subdivisions.AsSpan(4 * (z * patch.Width + x), 4);
                for (int p = 0; p < count; p++)
                {
                    int boundaryCount = MapSubdividedTriangle.Boundary(builder, x, z, parents[p], segments, boundary);
                    for (int i = 0; i < boundaryCount; i++) Add(boundary[i]);
                }
            }
        Vertices = compact ? new MapBoundaryVertexIndex(vertices, surface.Frame.RowDirection) : vertices;

        void Add(MapSurfaceVertex vertex)
        {
            if (vertices.TryGetValue(vertex.Address, out MapExactPoint point))
                MapSurfaceGeometryAdmission.RequireSharedVertexHeight(point, vertex, patch.Key);
            vertices[vertex.Address] = vertex.Exact;
        }
    }

    internal IEnumerable<KeyValuePair<MapLatticeAddress, MapExactPoint>> Along(MapExactXz first, MapExactXz last) =>
        Vertices is MapBoundaryVertexIndex indexed && (first.X == last.X || first.Z == last.Z)
            ? indexed.Along(first, last)
            : Vertices;
}
