using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Canonical geometry and conservative cell discovery in an effective world context.</summary>
internal static class MapEffectiveGeometry
{
    internal static MapFramePoint Presentation(MapScopedSurfaces view, MapExactPoint world) => new(view.Scope.Frame, new(
        (float)W(world.X).Subtract(MapWideRational.From((long)view.Scope.Frame.X * (long)KhaozEngine.Primitives.WorldFrame.Grid)).ToDouble(), world.Y.ToSingle(),
        (float)W(world.Z).Subtract(MapWideRational.From((long)view.Scope.Frame.Z * (long)KhaozEngine.Primitives.WorldFrame.Grid)).ToDouble()));
    internal static bool InScope(MapScopedSurfaces view, MapExactPoint world)
    {
        var rectangle = view.Scope.WorldRectangle();
        return world.X.CompareTo(rectangle.MinX) >= 0 && world.X.CompareTo(rectangle.MaxX) <= 0 &&
            world.Z.CompareTo(rectangle.MinZ) >= 0 && world.Z.CompareTo(rectangle.MaxZ) <= 0 &&
            (view.Scope.MinY is not { } low || world.Y.CompareTo(MapExactValue.FromSingle(low)) >= 0) &&
            (view.Scope.MaxY is not { } high || world.Y.CompareTo(MapExactValue.FromSingle(high)) <= 0);
    }
    internal static MapCompiledPatch Patch(MapScopedSurfaces view, MapPatchKey key)
    {
        using var admitted = view.Scope.SceneAdmission?.Enter();
        if (!view.TryAcquiredPatch(key, out var patch, out var status) || patch is null)
            throw new MapDocumentException(MapDocumentRefusal.PatchUnavailable, $"Missing effective patch '{key}' ({status}).")
            { Patch = key, SurfaceId = key.SurfaceId, PatchStatus = status, Operation = nameof(Patch) };
        var local = MapSurfaceCompiler.Compile(MapSpaceGeometry.Surface(view, key.SurfaceId), patch);
        try
        {
            var transformed = TransformPatch(view, local);
            if (!ReferenceEquals(local, transformed)) local.PreparationOwnership?.Dispose();
            return transformed;
        }
        catch { local.PreparationOwnership?.Dispose(); throw; }
    }
    internal static MapCompiledStrip Strip(MapScopedSurfaces view, MapWallStrip strip, MapBoundarySources? sources = null)
    {
        sources ??= new(view);
        return MapWallStripCompiler.Compile(strip,
            sources.Resolve(strip.LowerChain, MapSpaceGeometry.Record<MapBoundaryChain>(view, strip.LowerChain)),
            sources.Resolve(strip.UpperChain, MapSpaceGeometry.Record<MapBoundaryChain>(view, strip.UpperChain)));
    }
    internal static MapCompiledPatch TransformPatch(MapScopedSurfaces view, MapCompiledPatch local)
    {
        var kernel = view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, local.Key.SurfaceId);
        if (kernel is null || local.ExactVertices.Count == 0) return local;
        using var preparation = Scene.MapSceneAdmission.Current?.BeginPreparation();
        Scene.MapSceneAdmission.Current?.ReserveBytes(checked(2L * local.InventoryBytes));
        var vertices = local.ExactVertices.Select(kernel.Point).ToArray();
        var anchor = new MapSubmissionAnchor(vertices.Min(v => v.X.Floor()), vertices.Min(v => v.Y.Floor()), vertices.Min(v => v.Z.Floor()));
        var faces = local.Faces.Select(f => f with { Normal = Normal(new(vertices[f.A], vertices[f.B], vertices[f.C])) }).ToArray();
        var result = new MapCompiledPatch(local.Key, local.Role, anchor, local.VertexIds, vertices, vertices.Select(v => MapSubmissionGeometry.Offset(v, anchor)),
            faces, local.Paint, local.LegacyFallbackCells);
        result.PreparationOwnership = preparation?.Complete(result.InventoryBytes);
        return result;
    }
    internal static Vector3 Normal(MapExactTriangle t)
    {
        var ax = W(t.B.X).Subtract(W(t.A.X)); var ay = W(t.B.Y).Subtract(W(t.A.Y)); var az = W(t.B.Z).Subtract(W(t.A.Z));
        var bx = W(t.C.X).Subtract(W(t.A.X)); var by = W(t.C.Y).Subtract(W(t.A.Y)); var bz = W(t.C.Z).Subtract(W(t.A.Z));
        double x = ay.Multiply(bz).Subtract(az.Multiply(by)).ToDouble();
        double y = az.Multiply(bx).Subtract(ax.Multiply(bz)).ToDouble();
        double z = ax.Multiply(by).Subtract(ay.Multiply(bx)).ToDouble();
        double length = Math.Sqrt(x * x + y * y + z * z);
        if (!double.IsFinite(length) || length == 0) throw new MapDocumentException(MapDocumentRefusal.GeometryNotRepresentable, "Collapsed effective triangle.", new MapExactOverflowException())
        { Operation = nameof(Normal) };
        return new((float)(x / length), (float)(y / length), (float)(z / length));
    }
    internal static MapExactPoint Point(MapScopedSurfaces view, string surfaceId, MapExactPoint local) =>
        view.EffectiveContext?.Point(MapPrefabChildKind.Surface, surfaceId, local) ?? local;
    internal static MapExactXz Vertex(MapScopedSurfaces view, MapLatticeVertex vertex)
    {
        var local = MapSpaceGeometry.Surface(view, vertex.SurfaceId).Frame.WorldXz(vertex.Address);
        return view.EffectiveContext?.Xz(vertex.SurfaceId, local) ?? local;
    }
    internal static IReadOnlyList<MapExactXz> CellPolygon(MapScopedSurfaces view, MapPatchKey key, int slotCell)
    {
        var surface = MapSpaceGeometry.Surface(view, key.SurfaceId);
        return CellPolygon(surface.Frame, view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, key.SurfaceId), key, slotCell);
    }
    internal static MapExactXz[] CellPolygon(MapLatticeFrame frame, MapResourceTransform? kernel, MapPatchKey key, int slotCell)
    {
        long x = checked(key.SlotX * 64 + slotCell % 64), z = checked(key.SlotZ * 64 + slotCell / 64);
        return [Vertex(x, z), Vertex(x + 1, z), Vertex(x + 1, z + 1), Vertex(x, z + 1)];

        MapExactXz Vertex(long column, long row)
        {
            var local = frame.WorldXz(MapLatticeAddress.Corner(column, row));
            return kernel?.Xz(local) ?? local;
        }
    }
    internal static MapExactXz Vertex(MapEffectiveContext context, MapLatticeVertex vertex) =>
        context.Xz(vertex.SurfaceId, context.Surface(vertex.SurfaceId).Frame.WorldXz(vertex.Address));
    internal static IReadOnlyList<MapExactXz> CellPolygon(MapEffectiveContext context, MapPatchKey key, int slotCell)
    {
        long x = checked(key.SlotX * 64 + slotCell % 64), z = checked(key.SlotZ * 64 + slotCell / 64);
        return new[] { MapLatticeAddress.Corner(x, z), MapLatticeAddress.Corner(x + 1, z),
            MapLatticeAddress.Corner(x + 1, z + 1), MapLatticeAddress.Corner(x, z + 1) }.Select(a => Vertex(context, new(key.SurfaceId, a))).ToArray();
    }
    internal static MapCellRect CellRange(MapEffectiveContext context, string id, MapExactXz min, MapExactXz max) =>
        CellRange(context.Surface(id).Frame, context.Transform(MapPrefabChildKind.Surface, id), min, max);
    /// <summary>The cells of a surface that hold a world point. <paramref name="skipUnread"/> drops never-read patches.</summary>
    internal static IReadOnlyList<(long X, long Z)> CellCandidates(MapScopedSurfaces view, string surfaceId, MapExactXz world,
        bool skipUnread = false)
    {
        var surface = MapSpaceGeometry.Surface(view, surfaceId);
        var kernel = view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, surfaceId);
        if (kernel is null) return new[] { MapSpaceGeometry.Cell(surface.Frame, world) };
        return TurnedCellCandidates(surface.Frame, kernel, surfaceId, world, skipUnread ? view : null);
    }
    internal static IReadOnlyList<(long X, long Z)> TurnedCellCandidates(MapLatticeFrame frame, MapResourceTransform kernel,
        string surfaceId, MapExactXz world, MapScopedSurfaces? reads)
    {
        var (turnedX, turnedZ) = TurnBack(frame, kernel.Transform, world.X.ToDouble(), world.Z.ToDouble());
        var (x, z) = (checked((long)Math.Floor(turnedX)), checked((long)Math.Floor(turnedZ)));
        var result = new List<(long, long)>();
        if (MapTurnedCellProof.Holds(frame, kernel.Transform, turnedX, turnedZ))
        {
            var key = MapPatchKey.ForCell(surfaceId, x, z);
            if (Wanted(key) && Contains(CellPolygon(frame, kernel, key, MapLowerCellClassifier.SlotCell(x, z)), world, halfOpen: true))
                result.Add((x, z));
            return result.AsReadOnly();
        }
        for (long row = checked(z - 1); row <= checked(z + 1); row++)
            for (long column = checked(x - 1); column <= checked(x + 1); column++)
            {
                var key = MapPatchKey.ForCell(surfaceId, column, row);
                // Corners first, even for an unwanted cell: one that cannot be represented refuses the point.
                var polygon = CellPolygon(frame, kernel, key, MapLowerCellClassifier.SlotCell(column, row));
                if (Wanted(key) && Contains(polygon, world, halfOpen: true)) result.Add((column, row));
            }
        return result.AsReadOnly();

        bool Wanted(MapPatchKey key) => reads is null || reads.HasRead(key);
    }
    internal static MapCellRect CellRange(MapScopedSurfaces view, string id, MapExactXz min, MapExactXz max)
    {
        var surface = MapSpaceGeometry.Surface(view, id);
        var kernel = view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, id);
        return CellRange(surface.Frame, kernel, min, max);
    }
    internal static MapCellRect CellRange(MapLatticeFrame frame, MapResourceTransform? kernel, MapExactXz min, MapExactXz max)
    {
        if (kernel is null) return MapLatticeRanges.CellRange(frame, min, max);
        var corners = new[] { min, max, new(min.X, max.Z), new(max.X, min.Z) }
            .Select(p => InverseCell(frame, kernel.Transform, p.X.ToDouble(), p.Z.ToDouble())).ToArray();
        return new(checked(corners.Min(c => c.X) - 1), checked(corners.Min(c => c.Z) - 1),
            checked(corners.Max(c => c.X) + 2), checked(corners.Max(c => c.Z) + 2));
    }
    static (long X, long Z) InverseCell(MapLatticeFrame frame, MapEffectiveTransform pose, double worldX, double worldZ)
    {
        var (x, z) = TurnBack(frame, pose, worldX, worldZ);
        return (checked((long)Math.Floor(x)), checked((long)Math.Floor(z)));
    }
    /// <summary>A world point in the cell units of a turned lattice, rounded in binary64.</summary>
    internal static (double X, double Z) TurnBack(MapLatticeFrame frame, MapEffectiveTransform pose, double worldX, double worldZ)
    {
        var (s, c) = MapYawMath.SinCos(pose.YawRadians);
        double dx = worldX - pose.X, dz = worldZ - pose.Z;
        double x = (c * dx - s * dz) / pose.Scale / frame.CellUnitMetres.Exact().ToDouble();
        double z = (s * dx + c * dz) / pose.Scale / frame.CellUnitMetres.Exact().ToDouble();
        if (frame.RowDirection == MapRowDirection.NegativeZ) z = -z;
        return (x, z);
    }
    internal static bool Contains(IReadOnlyList<MapExactXz> polygon, MapExactXz point, bool halfOpen = false)
    {
        int sign = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            int cross = Cross(MapWideXz.From(polygon[i]), MapWideXz.From(polygon[(i + 1) % polygon.Count]), MapWideXz.From(point)).Sign;
            if (cross == 0) { if (halfOpen && i is 1 or 2) return false; continue; }
            if (sign != 0 && sign != cross) return false;
            sign = cross;
        }
        return sign != 0;
    }
    /// <summary>The corners of the rings of a room, at the place of its record.</summary>
    internal static IEnumerable<MapExactXz> Outline(MapEffectiveContext? context, MapPrismDomain prism) =>
        Outline(context?.Transform(MapPrefabChildKind.Record, prism.Id), prism);
    internal static IEnumerable<MapExactXz> Outline(MapResourceTransform? kernel, MapPrismDomain prism)
    {
        var addresses = prism.Footprint.Rects.SelectMany(r => new[] { MapLatticeAddress.Corner(r.MinX, r.MinZ),
            MapLatticeAddress.Corner(r.MaxX, r.MinZ), MapLatticeAddress.Corner(r.MaxX, r.MaxZ), MapLatticeAddress.Corner(r.MinX, r.MaxZ) })
            .Concat(prism.Footprint.Rings.SelectMany(r => r.Vertices));
        foreach (var address in addresses)
        {
            var point = prism.Footprint.Frame.WorldXz(address);
            if (kernel is null) yield return point;
            else
            {
                var world = kernel.Point(new(point.X, default, point.Z));
                yield return new(world.X, world.Z);
            }
        }
    }
    /// <summary>The ground under a patch that stands under this pose.</summary>
    internal static MapExactRect Bounds(MapLatticeFrame frame, MapResourceTransform? kernel, MapSurfacePatch patch) =>
        Bounds(Corners(frame, kernel, MapSurfaceRanges.Rectangle(patch)));
    internal static IEnumerable<MapExactXz> Corners(MapLatticeFrame frame, MapResourceTransform? kernel, MapCellRect cells) =>
        new[] { MapLatticeAddress.Corner(cells.MinX, cells.MinZ), MapLatticeAddress.Corner(cells.MaxXExclusive, cells.MinZ),
            MapLatticeAddress.Corner(cells.MaxXExclusive, cells.MaxZExclusive), MapLatticeAddress.Corner(cells.MinX, cells.MaxZExclusive) }
            .Select(a => frame.WorldXz(a)).Select(p => kernel?.Xz(p) ?? p);
    internal static MapExactRect Bounds(IEnumerable<MapExactXz> polygon)
    {
        var points = polygon.ToArray();
        return new(points.Min(p => p.X), points.Min(p => p.Z), points.Max(p => p.X), points.Max(p => p.Z));
    }

    internal static MapExactValue LegacyHeight(MapScopedSurfaces view, MapValidatedSurfacePatch patch, int slotCell, MapExactXz point)
    {
        var kernel = view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, patch.Surface.Id);
        if (kernel is null) return MapExactValue.FromSingle(MapLegacyBilinear.HeightMetres(patch.Surface, patch.Patch, point));
        var surface = patch.Surface;
        if (surface.Frame != MapLatticeFrame.ImportedMetreCentimetre || surface.PresencePolicy != MapPresencePolicy.LegacyTileWorld)
            throw new MapDocumentException(MapDocumentRefusal.SurfaceLegacyRecipeRequired, "legacy recipe: surface")
            { SurfaceId = surface.Id, Patch = patch.Patch.Key };
        int x = slotCell % 64 - patch.Patch.CellMinX, z = slotCell / 64 - patch.Patch.CellMinZ;
        if (x < 0 || x >= patch.Patch.Width || z < 0 || z >= patch.Patch.Depth)
            throw new MapDocumentException(MapDocumentRefusal.SurfaceLegacySampleOutOfCell, "missing bound: selected legacy cell outside patch")
            { SurfaceId = surface.Id, Patch = patch.Patch.Key, SlotCell = slotCell };
        var polygon = CellPolygon(view, patch.Patch.Key, slotCell);
        if (!Contains(polygon, point, halfOpen: true))
            throw new MapDocumentException(MapDocumentRefusal.SurfaceLegacySampleOutOfCell, "missing bound: point outside selected legacy cell")
            { SurfaceId = surface.Id, Patch = patch.Patch.Key, SlotCell = slotCell };
        // The selected frozen quadrilateral owns the sample. Its two affine charts map to the unit cell,
        // agree on their shared diagonal and retain exact fractions on every outer edge.
        var fractions = CellFractions(polygon, point, patch.Patch.Key, slotCell);
        float height = MapLegacyBilinear.Evaluate(patch.Patch.Height(x, z), patch.Patch.Height(x + 1, z),
            patch.Patch.Height(x, z + 1), patch.Patch.Height(x + 1, z + 1), fractions.X, fractions.Y);
        return kernel.Height(MapExactValue.FromSingle(height));
    }

    static Vector2 CellFractions(IReadOnlyList<MapExactXz> polygon, MapExactXz point, MapPatchKey patch, int slotCell)
    {
        var p = MapWideXz.From(point);
        var a = MapWideXz.From(polygon[0]); var b = MapWideXz.From(polygon[1]);
        var c = MapWideXz.From(polygon[2]); var d = MapWideXz.From(polygon[3]);
        if (Triangle(a, b, c, out var u, out var v)) return new((float)u.Add(v).ToDouble(), (float)v.ToDouble());
        if (Triangle(a, c, d, out u, out v)) return new((float)u.ToDouble(), (float)u.Add(v).ToDouble());
        throw new MapDocumentException(MapDocumentRefusal.SurfaceLegacySampleOutOfCell, "missing bound: point outside selected legacy cell")
        { SurfaceId = patch.SurfaceId, Patch = patch, SlotCell = slotCell };

        bool Triangle(MapWideXz first, MapWideXz second, MapWideXz third, out MapWideRational u, out MapWideRational v)
        {
            var area = Cross(first, second, third);
            var ab = Cross(first, second, p); var bc = Cross(second, third, p); var ca = Cross(third, first, p);
            u = v = default;
            if (area.Sign == 0 || (area.Sign > 0 ? ab.Sign < 0 || bc.Sign < 0 || ca.Sign < 0 : ab.Sign > 0 || bc.Sign > 0 || ca.Sign > 0)) return false;
            u = Cross(first, p, third).Divide(area); v = ab.Divide(area);
            return true;
        }
    }

    internal static MapExactValue? SpanHeight(MapBoundFaceContext context, MapCellDemand cell, MapExactXz point, long offsetUnits)
    {
        var patch = context.ValidatedPatch(cell.Patch);
        var offset = patch.Surface.Frame.Metres(new(offsetUnits, 1));
        var kernel = context.View.EffectiveContext?.Transform(MapPrefabChildKind.Surface, cell.Patch.SurfaceId);
        if (kernel is null) return MapSpaceGeometry.Height(context.Faces(cell), point)?.Add(offset);
        var local = context.LocalCompiled(cell.Patch);
        foreach (var face in local.Faces.Where(f => f.Key.Primitive == cell.SlotCell))
        {
            var triangle = local.ExactTriangle(face);
            MapExactPoint Raised(MapExactPoint vertex) => kernel.Point(vertex with { Y = vertex.Y.Add(offset) });
            if (MapSubdividedTriangle.Height(new(Raised(triangle.A), Raised(triangle.B), Raised(triangle.C)), point.X, point.Z) is { } height) return height;
        }
        return null;
    }

    internal static MapCellRefinement RefinePolygon(IReadOnlyList<MapBoundFace> lower, IReadOnlyList<MapBoundFace>? upper,
        IReadOnlyList<MapExactXz> boundary, MapRefinementLimits limits, MapRefinementWork? work = null) =>
        RefinePolygonWide(lower, upper, boundary.Select(MapWideXz.From).ToArray(), limits, work).Narrow();

    internal static MapWideCellRefinement RefinePolygonWide(IReadOnlyList<MapBoundFace> lower, IReadOnlyList<MapBoundFace>? upper,
        IReadOnlyList<MapWideXz> boundary, MapRefinementLimits limits, MapRefinementWork? work = null, MapWaterWorkBudget? budget = null)
    {
        using var demandScope = DemandDiagnostics.Enter(lower, "MapEffectiveGeometry.RefinePolygon");
        try
        {
            int lowerCount = lower.Count;
            int? upperCount = null;
            if (DemandDiagnostics.Check(limits, "MapEffectiveGeometry.MaxSourceFacesPerBound.1", "MaxSourceFacesPerBound", 0, lowerCount, limits.MaxSourceFacesPerBound, lowerCount > limits.MaxSourceFacesPerBound, CapacityDemandLifetime.Cumulative, allowanceSource: limits) || DemandDiagnostics.Check(limits, "MapEffectiveGeometry.MaxSourceFacesPerBound.2", "MaxSourceFacesPerBound", 0, (upperCount = upper?.Count) ?? 0, limits.MaxSourceFacesPerBound, upperCount > limits.MaxSourceFacesPerBound, CapacityDemandLifetime.Cumulative, allowanceSource: limits))
                return MapWideCellRefinement.Failure(MapRefinementStatus.CapacityExceeded, "source faces",
                    new(MapDocumentRefusal.WorkCapacityExceeded, "source faces")
                    {
                        Budget = "MaxSourceFacesPerBound",
                        ActualCount = lowerCount > limits.MaxSourceFacesPerBound ? lowerCount : upperCount,
                        Limit = limits.MaxSourceFacesPerBound,
                        FieldPath = lowerCount > limits.MaxSourceFacesPerBound ? "lower" : "upper"
                    });
            var clip = boundary.ToList();
            if (AreaWide(clip).Sign == 0) return MapWideCellRefinement.Failure(MapRefinementStatus.Invalid, "cell",
                new(MapDocumentRefusal.BoundsInvalid, "cell") { FieldPath = "boundary" });
            if (AreaWide(clip).Sign < 0) clip.Reverse();
            budget?.Charge((long)lowerCount + (upperCount ?? 0));
            var bottom = ClipFaces(lower); var top = upper is null ? new List<WideFace>() : ClipFaces(upper);
            long pairs = upper is null ? 0 : checked((long)bottom.Count * top.Count);
            budget?.Charge(pairs);
            if (work is not null) work.ChargedPairs = pairs;
            if (DemandDiagnostics.Check(limits, "MapEffectiveGeometry.MaxPairChecks.1", "MaxPairChecks", 0, pairs, limits.MaxPairChecks, pairs > limits.MaxPairChecks, CapacityDemandLifetime.Cumulative, allowanceSource: limits)) return MapWideCellRefinement.Failure(MapRefinementStatus.CapacityExceeded, "pair checks",
                new(MapDocumentRefusal.WorkCapacityExceeded, "pair checks")
                { Budget = "MaxPairChecks", ActualCount = pairs, Limit = limits.MaxPairChecks });
            var vertices = new SortedSet<MapWideXz>();
            var faces = new List<MapWideRefinementFace>();
            MapDocumentFinding? capacity = null;
            MapWideRational? separation = null;
            foreach (var lo in bottom)
                if (upper is null) { if (!Emit(lo, null, lo.Polygon)) return Capacity(); }
                else foreach (var hi in top)
                {
                    if (work is not null) work.BoundingBoxComparisons++;
                    if (!WideBoundsOverlap(lo.Polygon, hi.Polygon)) continue;
                    if (work is not null) work.PositiveBoundingBoxPairs++;
                    var intersection = Intersect(lo.Polygon, hi.Polygon);
                    if (AreaWide(intersection).Sign == 0) continue;
                    if (work is not null) work.PositiveIntersections++;
                    if (!Emit(lo, hi, intersection)) return Capacity();
                }
            return new(MapRefinementStatus.Complete, Array.AsReadOnly(vertices.ToArray()), faces.AsReadOnly(),
                AreaWide(clip), Sum(bottom), default, Array.Empty<MapLegacyCellTag>(), upper is null ? null : Sum(top),
                separation, (int)pairs, null);

            List<WideFace> ClipFaces(IReadOnlyList<MapBoundFace> source)
            {
                var result = new List<WideFace>();
                foreach (var face in source.OrderBy(f => f.Key))
                {
                    var t = face.Triangle;
                    if (MapSubdividedTriangle.CrossWide(t.A, t.B, t.C).Sign == 0) throw new MapDocumentException(MapDocumentRefusal.GeometryNotRepresentable, "degenerate triangle")
                    { Patch = face.Key.Patch, SurfaceId = face.Key.Patch?.SurfaceId, SlotCell = face.Key.Primitive, Operation = nameof(RefinePolygonWide) };
                    var triangle = new[] { new MapExactXz(t.A.X, t.A.Z), new(t.B.X, t.B.Z), new(t.C.X, t.C.Z) }.Select(MapWideXz.From).ToList();
                    if (AreaWide(triangle).Sign < 0) triangle.Reverse();
                    var polygon = Intersect(triangle, clip);
                    if (AreaWide(polygon).Sign > 0) result.Add(new(face, polygon));
                }
                return result;
            }
            bool Emit(WideFace lo, WideFace? hi, IReadOnlyList<MapWideXz> polygon)
            {
                if (DemandDiagnostics.Check(limits, "MapEffectiveGeometry.MaxRefinementFaces.1", "MaxRefinementFaces", faces.Count, 1, limits.MaxRefinementFaces, faces.Count >= limits.MaxRefinementFaces, CapacityDemandLifetime.Cumulative, allowanceSource: limits))
                {
                    capacity = new(MapDocumentRefusal.WorkCapacityExceeded, "refinement faces or vertices")
                    { Budget = "MaxRefinementFaces", ActualCount = (long)faces.Count + 1, Limit = limits.MaxRefinementFaces };
                    return false;
                }
                var points = new List<MapWideXz>();
                MapWideRational? faceSeparation = null;
                foreach (var wide in polygon)
                {
                    var point = wide;
                    if (!vertices.Contains(point) && DemandDiagnostics.Check(limits, "MapEffectiveGeometry.MaxRefinementVertices.1", "MaxRefinementVertices", vertices.Count, 1, limits.MaxRefinementVertices, vertices.Count >= limits.MaxRefinementVertices, CapacityDemandLifetime.Cumulative, allowanceSource: limits))
                    {
                        capacity = new(MapDocumentRefusal.WorkCapacityExceeded, "refinement faces or vertices")
                        { Budget = "MaxRefinementVertices", ActualCount = (long)vertices.Count + 1, Limit = limits.MaxRefinementVertices };
                        return false;
                    }
                    vertices.Add(point); points.Add(point);
                    if (hi is not null)
                    {
                        var delta = HeightWide(hi.Face.Triangle, wide).Subtract(HeightWide(lo.Face.Triangle, wide));
                        faceSeparation = faceSeparation is { } current ? MapWideRational.Min(current, delta) : delta;
                        separation = separation is { } total ? MapWideRational.Min(total, delta) : delta;
                    }
                }
                faces.Add(new(lo.Face.Key, hi?.Face.Key, MapWideRefinementGeometry.Normalize(points), faceSeparation));
                return true;
            }
            MapWideCellRefinement Capacity() => MapWideCellRefinement.Failure(MapRefinementStatus.CapacityExceeded, "refinement faces or vertices", capacity);
        }
        catch (Exception error) when (error is MapExactOverflowException or OverflowException)
        {
            return MapWideCellRefinement.Failure(MapRefinementStatus.NotRepresentable, "overflow",
            new(MapDocumentRefusal.GeometryNotRepresentable, "overflow") { Operation = nameof(RefinePolygonWide) });
        }
        catch (MapDocumentException error)
        { return MapWideCellRefinement.Failure(MapRefinementStatus.Invalid, error.Message, MapDocumentFinding.FromException(error)); }
    }
    sealed record WideFace(MapBoundFace Face, IReadOnlyList<MapWideXz> Polygon);
    static MapWideRational Sum(IEnumerable<WideFace> faces) => faces.Aggregate(default(MapWideRational), (sum, f) => sum.Add(AreaWide(f.Polygon)));
    static bool WideBoundsOverlap(IReadOnlyList<MapWideXz> a, IReadOnlyList<MapWideXz> b) =>
        a.Min(p => p.X).CompareTo(b.Max(p => p.X)) < 0 && b.Min(p => p.X).CompareTo(a.Max(p => p.X)) < 0 &&
        a.Min(p => p.Z).CompareTo(b.Max(p => p.Z)) < 0 && b.Min(p => p.Z).CompareTo(a.Max(p => p.Z)) < 0;
    internal static MapWideRational AreaWide(IReadOnlyList<MapWideXz> polygon)
    {
        MapWideRational sum = default;
        if (polygon.Count < 3) return sum;
        // Offset cross products keep large absolute origins out of the arithmetic magnitudes.
        for (int i = 1; i + 1 < polygon.Count; i++) sum = sum.Add(Cross(polygon[0], polygon[i], polygon[i + 1]));
        return sum.Divide(MapWideRational.From(2));
    }
    static MapWideRational Cross(MapWideXz a, MapWideXz b, MapWideXz c) =>
        b.X.Subtract(a.X).Multiply(c.Z.Subtract(a.Z)).Subtract(b.Z.Subtract(a.Z).Multiply(c.X.Subtract(a.X)));
    internal static MapWideRational HeightWide(MapExactTriangle t, MapWideXz p)
    {
        var a = new MapWideXz(W(t.A.X), W(t.A.Z)); var b = new MapWideXz(W(t.B.X), W(t.B.Z)); var c = new MapWideXz(W(t.C.X), W(t.C.Z));
        var area = Cross(a, b, c);
        return W(t.A.Y).Add(W(t.B.Y).Subtract(W(t.A.Y)).Multiply(Cross(a, p, c).Divide(area)))
            .Add(W(t.C.Y).Subtract(W(t.A.Y)).Multiply(Cross(a, b, p).Divide(area)));
    }
    internal static List<MapWideXz> Intersect(IReadOnlyList<MapWideXz> source, IReadOnlyList<MapWideXz> clip, MapOccupiedClipWork? work = null)
    {
        var output = source.ToList();
        for (int i = 0; i < clip.Count && output.Count != 0; i++)
        {
            work?.Charge(output.Count);
            output = ClipHalfPlane(output, clip[i], clip[(i + 1) % clip.Count]);
        }
        return output.Distinct().ToList();
    }
    internal static List<MapWideXz> ClipHalfPlane(IReadOnlyList<MapWideXz> source, MapWideXz a, MapWideXz b, bool inside = true)
    {
        var output = new List<MapWideXz>();
        if (source.Count == 0) return output;
        var previous = source[^1]; var previousSide = Cross(a, b, previous);
        bool Kept(MapWideRational side) => inside ? side.Sign >= 0 : side.Sign <= 0;
        foreach (var current in source)
        {
            var side = Cross(a, b, current);
            if (Kept(side) != Kept(previousSide))
            {
                var fraction = previousSide.Divide(previousSide.Subtract(side));
                output.Add(new(previous.X.Add(current.X.Subtract(previous.X).Multiply(fraction)), previous.Z.Add(current.Z.Subtract(previous.Z).Multiply(fraction))));
            }
            if (Kept(side)) output.Add(current);
            previous = current; previousSide = side;
        }
        return output.Distinct().ToList();
    }
    static IReadOnlyList<MapExactXz> Normalize(List<MapExactXz> polygon)
    {
        if (AreaWide(polygon.Select(MapWideXz.From).ToArray()).Sign < 0) polygon.Reverse();
        int first = 0;
        for (int i = 1; i < polygon.Count; i++) if (polygon[i].CompareTo(polygon[first]) < 0) first = i;
        return Array.AsReadOnly(Enumerable.Range(0, polygon.Count).Select(i => polygon[(first + i) % polygon.Count]).ToArray());
    }
    internal static MapExactValue Area(IReadOnlyList<MapExactXz> polygon) => Narrow(AreaWide(polygon.Select(MapWideXz.From).ToArray()).Abs());
    static MapWideRational W(MapExactValue value) => MapWideRational.From(value);
    static MapExactValue Narrow(MapWideRational value) => MapSubdividedTriangle.Narrow(value);
}
