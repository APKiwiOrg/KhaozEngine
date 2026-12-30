using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using KhaozEngine.Diagnostics;
using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.MapDoc.Spaces;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Compiles authored cells into bounded canonical faces without changing the document.</summary>
public static class MapSurfaceCompiler
{
    public const int MaxFacesPerPatch = 65_536;
    public const int MaxChildrenPerParent = 192;

    public static MapCompiledPatch Compile(MapSurfaceRef surface, MapSurfacePatch patch) =>
        Compile(surface, patch, MapSlotCellMask.All, MaxFacesPerPatch);

    internal static MapCompiledPatch Compile(MapSurfaceRef surface, MapSurfacePatch patch, int maxFaces) =>
        Compile(surface, patch, MapSlotCellMask.All, maxFaces);

    internal static MapCompiledPatch Compile(MapSurfaceRef surface, MapSurfacePatch patch, MapSlotCellMask cells, int maxFaces) =>
        Compile(new MapValidatedSurfacePatch(surface, patch), cells, maxFaces);

    internal static MapCompiledPatch Compile(MapValidatedSurfacePatch validated, MapSlotCellMask cells, int maxFaces) =>
        Compile(validated, cells, maxFaces, logical: false);

    // The shared triangulation entry. Logical compilation also emits the legacy fallback cells (NoDraw or a zero
    // underlay) through the same kernel, for consumers that sample them without installing them. Physical
    // compilation never takes the logical path, so its faces and fallback list are unchanged.
    internal static MapCompiledPatch Compile(MapValidatedSurfacePatch validated, MapSlotCellMask cells, int maxFaces, bool logical)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (maxFaces < 0) throw new ArgumentOutOfRangeException(nameof(maxFaces));
        MapSurfaceRef surface = validated.Surface;
        MapSurfacePatch patch = validated.Patch;
        using var preparation = Scene.MapSceneAdmission.Current?.BeginPreparation();
        Scene.MapSceneAdmission.Current?.BeforeCompile(patch, cells, surface, logical);
        try
        {
            long count = CountFaces(validated, cells, logical);
            CheckFaceLimit(surface, patch, count, maxFaces, validated);
            if (surface.Role == MapSurfaceRole.PaintOverride)
                throw new MapDocumentException(MapDocumentRefusal.SurfacePaintPhysicalCompileUnsupported, "paint override has no physical faces. Use ApplyPaintOverride.")
                { Patch = patch.Key, SurfaceId = surface.Id };
            var result = CompileCore(surface, patch, cells, (int)count, logical);
            result.PreparationOwnership = preparation?.Complete(result.InventoryBytes);
            return result;
        }
        catch (Exception error) when (error is MapExactOverflowException or OverflowException)
        {
            throw new MapDocumentException(MapDocumentRefusal.GeometryNotRepresentable, "surface geometry is not representable", error)
            { Patch = patch.Key, SurfaceId = surface.Id, Operation = nameof(Compile) };
        }
    }

    internal static long SubdivisionWorkspaceBytes(MapSurfacePatch patch) => checked(16L * patch.Width * patch.Depth);

    internal static void CheckFaceLimit(MapSurfaceRef surface, MapSurfacePatch patch, long count, int maxFaces,
        object validation)
    {
        if (DemandDiagnostics.Check(validation, "MapSurfaceCompiler.MaxFacesPerPatch.1", "MaxFacesPerPatch", 0, count, maxFaces,
            count > maxFaces, CapacityDemandLifetime.Cumulative))
            throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, $"compiled patch exceeds face budget {maxFaces}")
            { Patch = patch.Key, SurfaceId = surface.Id, Budget = "MaxFacesPerPatch", ActualCount = count, Limit = maxFaces };
    }

    internal static long CountFaces(MapSurfaceRef surface, MapSurfacePatch patch, MapSlotCellMask cells) =>
        CountFaces(new MapValidatedSurfacePatch(surface, patch), cells, logical: false);

    internal static long CountFaces(MapValidatedSurfacePatch validated, MapSlotCellMask cells, bool logical)
    {
        ArgumentNullException.ThrowIfNull(cells);
        MapSurfaceRef surface = validated.Surface;
        MapSurfacePatch patch = validated.Patch;
        using var subdivisionWorkspace = Scene.MapSceneAdmission.Current?.Workspace();
        subdivisionWorkspace?.Reserve(SubdivisionWorkspaceBytes(patch));
        int[] subdivisions = Subdivisions(patch);
        long count = 0;
        for (int z = 0; z < patch.Depth; z++)
            for (int x = 0; x < patch.Width; x++)
            {
                if (!cells.Contains(SlotCell(patch, x, z)) || !patch.IsPresent(x, z)) continue;
                MapSurfaceCell cell = patch.Cells[z * patch.Width + x];
                if (!logical && Fallback(surface, cell)) continue;
                ReadOnlySpan<int> segments = subdivisions.AsSpan(4 * (z * patch.Width + x), 4);
                count = checked(count + CountParents(patch, x, z, segments));
            }
        return count;
    }

    // Internal callers validate each borrowed patch once before counting individual demanded cells.
    internal static long CountFaces(MapSurfaceRef surface, MapSurfacePatch patch, int slotCell)
    {
        if (slotCell is < 0 or >= 4096) throw new ArgumentOutOfRangeException(nameof(slotCell));
        int x = slotCell % 64 - patch.CellMinX, z = slotCell / 64 - patch.CellMinZ;
        if (x < 0 || x >= patch.Width || z < 0 || z >= patch.Depth || !patch.IsPresent(x, z) ||
            Fallback(surface, patch.Cells[z * patch.Width + x])) return 0;
        Span<int> segments = stackalloc int[4];
        segments.Clear();
        foreach (MapEdgeSubdivision edge in patch.EdgeSubdivisions)
            if (edge.CellX == x && edge.CellZ == z) segments[(int)edge.Edge] = edge.Segments;
        return CountParents(patch, x, z, segments);
    }

    static long CountParents(MapSurfacePatch patch, int x, int z, ReadOnlySpan<int> segments)
    {
        Span<MapLatticeTriangle> parents = stackalloc MapLatticeTriangle[4];
        int parentCount = Describe(patch, x, z, parents);
        long count = 0;
        for (int i = 0; i < parentCount; i++)
            count = checked(count + MapSubdividedTriangle.CountChildren(parents[i], segments));
        return count;
    }

    static MapCompiledPatch CompileCore(MapSurfaceRef surface, MapSurfacePatch patch, MapSlotCellMask cells, int count, bool logical)
    {
        MapSubmissionAnchor anchor = Anchor(surface, patch);
        var vertexBuilder = new MapSurfaceVertexBuilder(surface, patch, anchor);
        var vertices = new List<MapVertexId>();
        var exact = new List<MapExactPoint>();
        var offsets = new List<Vector3>();
        var indices = new Dictionary<MapVertexId, int>();
        var faces = new List<MapCompiledFace>(count);
        var paint = new List<MapPaintCoverage>(count);
        var fallback = new List<MapFallbackCell>();
        using var subdivisionWorkspace = Scene.MapSceneAdmission.Current?.Workspace();
        subdivisionWorkspace?.Reserve(SubdivisionWorkspaceBytes(patch));
        int[] subdivisions = Subdivisions(patch);
        Span<MapLatticeTriangle> parents = stackalloc MapLatticeTriangle[4];
        Span<MapSurfaceVertex> boundary = stackalloc MapSurfaceVertex[MaxChildrenPerParent];
        for (int z = 0; z < patch.Depth; z++)
            for (int x = 0; x < patch.Width; x++)
            {
                int primitive = SlotCell(patch, x, z);
                if (!cells.Contains(primitive) || !patch.IsPresent(x, z)) continue;
                MapSurfaceCell cell = patch.Cells[z * patch.Width + x];
                if (!logical && Fallback(surface, cell))
                {
                    fallback.Add(new(primitive, patch.Height(x, z), patch.Height(x + 1, z),
                        patch.Height(x, z + 1), patch.Height(x + 1, z + 1)));
                    continue;
                }
                int parentCount = Describe(patch, x, z, parents);
                ReadOnlySpan<int> segments = subdivisions.AsSpan(4 * (z * patch.Width + x), 4);
                for (byte p = 0; p < parentCount; p++)
                {
                    MapLatticeTriangle parent = parents[p];
                    // Normalize to the floor winding before walking the D4 boundary sequence.
                    if (surface.Frame.RowDirection == MapRowDirection.PositiveZ)
                        parent = new(parent.A, parent.C, parent.B, parent.Overlay);
                    int boundaryCount = MapSubdividedTriangle.Boundary(vertexBuilder, x, z, parent, segments, boundary);
                    if (boundaryCount == 3)
                        Emit(boundary[0], boundary[1], boundary[2], p, 0, parent.Overlay, primitive, cell);
                    else
                    {
                        MapSurfaceVertex centre = vertexBuilder.Centre(x, z, parent,
                            vertexBuilder.Point(x, z, parent.A), vertexBuilder.Point(x, z, parent.B),
                            vertexBuilder.Point(x, z, parent.C));
                        for (ushort child = 0; child < boundaryCount; child++)
                            Emit(centre, boundary[child], boundary[(child + 1) % boundaryCount], p, child,
                                parent.Overlay, primitive, cell);
                    }
                }
            }
        if (faces.Count != count) throw new InvalidOperationException("surface face count disagrees with emission");
        return new(patch.Key, surface.Role, anchor, vertices, exact, offsets, faces, paint, fallback);

        int Vertex(MapSurfaceVertex vertex)
        {
            var id = new MapVertexId(surface.Id, vertex.Address);
            if (indices.TryGetValue(id, out int index))
            {
                MapSurfaceGeometryAdmission.RequireSharedVertexHeight(exact[index], vertex, patch.Key);
                return index;
            }
            index = vertices.Count;
            indices.Add(id, index);
            vertices.Add(id);
            exact.Add(vertex.Exact);
            offsets.Add(vertex.Offset);
            return index;
        }

        void Emit(MapSurfaceVertex a, MapSurfaceVertex b, MapSurfaceVertex c, byte parent, ushort child,
            bool overlay, int primitive, MapSurfaceCell cell)
        {
            int ia = Vertex(a), ib = Vertex(b), ic = Vertex(c);
            bool ceiling = surface.Role == MapSurfaceRole.Ceiling;
            if (ceiling) (ib, ic) = (ic, ib);
            Vector3 normal = Vector3.Normalize(Vector3.Cross(offsets[ib] - offsets[ia], offsets[ic] - offsets[ia]));
            if (!float.IsFinite(normal.X) || !float.IsFinite(normal.Y) || !float.IsFinite(normal.Z))
                throw new MapDocumentException(MapDocumentRefusal.GeometryNotRepresentable, "surface submission normal is not representable")
                { Patch = patch.Key, SurfaceId = surface.Id, SlotCell = primitive, Operation = nameof(Compile) };
            var key = new MapFaceKey(surface.Id, patch.Key, primitive, parent, child, MapSide.Front);
            faces.Add(new(key, ceiling ? MapFaceRole.Ceiling : MapFaceRole.SupportFloor, ia, ib, ic, normal));
            paint.Add(new(key, cell.Underlay, cell.Overlay, overlay && cell.Overlay != 0,
                (cell.Flags & MapCellFlags.FeatherOverlay) != 0));
        }
    }

    internal static int Describe(MapSurfacePatch patch, int x, int z, Span<MapLatticeTriangle> parents)
    {
        MapSurfaceCell cell = patch.Cells[z * patch.Width + x];
        bool split = MapSurfaceTopology.SplitSwNe(patch.Height(x, z), patch.Height(x + 1, z),
            patch.Height(x, z + 1), patch.Height(x + 1, z + 1), cell.Cut, cell.Rotation, cell.Topology);
        return MapSurfaceTopology.Triangulate(cell.Overlay == 0 ? MapOverlayCut.Full : cell.Cut,
            cell.Rotation, split, parents);
    }

    static int[] Subdivisions(MapSurfacePatch patch)
    {
        var segments = new int[patch.Cells.Length * 4];
        foreach (MapEdgeSubdivision edge in patch.EdgeSubdivisions)
            segments[4 * (edge.CellZ * patch.Width + edge.CellX) + (int)edge.Edge] = edge.Segments;
        return segments;
    }

    /// <summary>The legacy fallback cells a physical compile of <paramref name="cells"/> lists, in the same z then x order,
    /// for a caller that reuses faces from another compile and must not compile the patch again.</summary>
    internal static IReadOnlyList<MapFallbackCell> FallbackCells(MapValidatedSurfacePatch validated, MapSlotCellMask cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        MapSurfacePatch patch = validated.Patch;
        var fallback = new List<MapFallbackCell>();
        for (int z = 0; z < patch.Depth; z++)
            for (int x = 0; x < patch.Width; x++)
            {
                if (!cells.Contains(SlotCell(patch, x, z)) || !patch.IsPresent(x, z) ||
                    !Fallback(validated.Surface, patch.Cells[z * patch.Width + x])) continue;
                fallback.Add(new(SlotCell(patch, x, z), patch.Height(x, z), patch.Height(x + 1, z),
                    patch.Height(x, z + 1), patch.Height(x + 1, z + 1)));
            }
        return fallback;
    }

    static int SlotCell(MapSurfacePatch patch, int x, int z) =>
        (patch.CellMinZ + z) * MapPatchKey.SlotCells + patch.CellMinX + x;

    internal static bool Fallback(MapSurfaceRef surface, MapSurfaceCell cell) =>
        surface.PresencePolicy == MapPresencePolicy.LegacyTileWorld &&
        (cell.Underlay == 0 || (cell.Flags & MapCellFlags.NoDraw) != 0);

    internal static void Validate(MapSurfaceRef surface, MapSurfacePatch patch, MapBoundFaceWork? work = null)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (work is not null) work.PatchValidations++;
        IReadOnlyList<MapDocumentFinding> findings = patch.ValidateLocalFindings();
        if (findings.Count != 0) throw MapSurfacePatchCodec.LocalRefusal(findings);
        ArgumentNullException.ThrowIfNull(surface);
        MapSurfaceJson.RequirePaintPriority(surface);
        if (surface.Id != patch.Key.SurfaceId || surface.Frame is null ||
            !Enum.IsDefined(surface.Role) || !Enum.IsDefined(surface.PresencePolicy))
            throw new MapDocumentException(surface.Id != patch.Key.SurfaceId ? MapDocumentRefusal.AuthoredValueMismatch
                : surface.Frame is null ? MapDocumentRefusal.SchemaValueRequired : MapDocumentRefusal.SchemaEnumUnsupported,
                "invalid surface metadata or patch surface id")
            {
                SurfaceId = surface.Id,
                Patch = patch.Key,
                ResolutionStatus = MapResolveStatus.Invalid,
                FieldPath = surface.Id != patch.Key.SurfaceId ? "Key.SurfaceId" : surface.Frame is null ? "Frame"
                    : !Enum.IsDefined(surface.Role) ? "Role" : "PresencePolicy",
                EnumType = surface.Id != patch.Key.SurfaceId || surface.Frame is null ? null
                    : !Enum.IsDefined(surface.Role) ? typeof(MapSurfaceRole) : typeof(MapPresencePolicy),
                ActualInteger = surface.Id != patch.Key.SurfaceId || surface.Frame is null ? null
                    : !Enum.IsDefined(surface.Role) ? (byte)surface.Role : (byte)surface.PresencePolicy,
            };
        if (surface.PresencePolicy == MapPresencePolicy.LegacyTileWorld &&
            surface.Frame != MapLatticeFrame.ImportedMetreCentimetre)
            throw new MapDocumentException(MapDocumentRefusal.SurfaceLegacyRecipeRequired, "LegacyTileWorld requires ImportedMetreCentimetre")
            { SurfaceId = surface.Id, Patch = patch.Key, FieldPath = "Frame" };
        for (int z = 0; z < patch.Depth; z++)
            for (int x = 0; x < patch.Width; x++)
            {
                MapSurfaceCell cell = patch.Cells[z * patch.Width + x];
                if (surface.PresencePolicy == MapPresencePolicy.Native && (cell.Flags & MapCellFlags.NoDraw) != 0)
                    throw new MapDocumentException(MapDocumentRefusal.SurfaceNativeNoDrawUnsupported, "Native surfaces refuse NoDraw")
                    { SurfaceId = surface.Id, Patch = patch.Key, SlotCell = SlotCell(patch, x, z), FieldPath = $"Cells[{z * patch.Width + x}].Flags" };
                _ = MapSurfaceTopology.SplitSwNe(patch.Height(x, z), patch.Height(x + 1, z),
                    patch.Height(x, z + 1), patch.Height(x + 1, z + 1), cell.Cut, cell.Rotation, cell.Topology);
            }
    }

    internal static MapSubmissionAnchor Anchor(MapSurfaceRef surface, MapSurfacePatch patch)
    {
        if (surface.PresencePolicy == MapPresencePolicy.LegacyTileWorld)
            return new(checked(patch.Key.SlotX * 64), 0, checked(-patch.Key.SlotZ * 64));
        MapExactXz first = surface.Frame.WorldXz(patch.CornerAddress(0, 0));
        MapExactXz last = surface.Frame.WorldXz(patch.CornerAddress(patch.Width, patch.Depth));
        int min = patch.Heights[0], max = min;
        foreach (int height in patch.Heights) { min = Math.Min(min, height); max = Math.Max(max, height); }
        return MapSubmissionGeometry.Anchor(first, last,
            surface.Frame.Metres(new MapExactValue((long)min + max, 2)));
    }

    public static MapExactValue? ExactHeight(MapSurfaceRef surface, MapSurfacePatch patch,
        MapExactValue worldX, MapExactValue worldZ)
    {
        MapCompiledPatch compiled = Compile(surface, patch);
        try
        {
            // Emission is in face-key order, including on shared boundaries.
            foreach (MapCompiledFace face in compiled.Faces)
                if (MapSubdividedTriangle.Height(compiled.ExactTriangle(face), worldX, worldZ) is { } height)
                    return height;
            return null;
        }
        catch (MapExactOverflowException error)
        {
            throw new MapDocumentException(MapDocumentRefusal.GeometryNotRepresentable, "surface height is not representable", error)
            { SurfaceId = surface.Id, Patch = patch.Key, Operation = nameof(ExactHeight) };
        }
    }

    /// <summary>Whole-face compatibility adapter. Split materials require <see cref="MapPartialPaintCompiler"/>.</summary>
    public static MapCompiledPatch ApplyPaintOverride(MapCompiledPatch target, MapSurfaceRef overrideSurface,
        MapSurfacePatch overridePatch) => MapSurfacePaintOverride.Apply(target, overrideSurface, overridePatch);
}
