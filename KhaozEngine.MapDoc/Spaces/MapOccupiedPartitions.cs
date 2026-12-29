using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed record MapOccupiedPiece(string SpaceId, string FragmentId, MapOccupiedBoundary LowerBoundary,
    MapOccupiedBoundary UpperBoundary, IReadOnlyList<MapWideXz> Polygon, IReadOnlyList<MapBoundFace> LowerFaces,
    IReadOnlyList<MapBoundFace>? UpperFaces, MapExactValue? LowerPlane, MapExactValue? UpperPlane)
{
    internal IReadOnlyList<string> Path { get; init; } = Array.Empty<string>();
    internal MapRecordRef? AuthoredParent { get; init; }
    internal MapWideRational Bottom(MapWideXz p) => LowerPlane is { } plane ? MapWideRational.From(plane) :
        MapSpaceGeometry.HeightWide(LowerFaces, p) ?? throw new MapDocumentException(MapDocumentRefusal.PatchUnavailable, "missing geometry: occupied lower bound")
        { SpaceId = SpaceId, OwnerId = LowerBoundary.OwnerId, FieldPath = "Lower" };
    internal MapWideRational? Top(MapWideXz p) => UpperPlane is { } plane ? MapWideRational.From(plane) : UpperFaces is null ? null :
        MapSpaceGeometry.HeightWide(UpperFaces, p) ?? throw new MapDocumentException(MapDocumentRefusal.PatchUnavailable, "missing geometry: occupied upper bound")
        { SpaceId = SpaceId, OwnerId = UpperBoundary.OwnerId, FieldPath = "Upper" };
    // Upper lifts are selected only after a finite Top, including the water region builder's finite-top branches.
    internal MapWidePoint Lift(MapWideXz p, bool upper) => new(p.X, upper ? Top(p)
        ?? throw new InvalidOperationException("open top has no plane") : Bottom(p), p.Z);
}

/// <summary>One identified partition shared by membership, columns and downstream water geometry. Planes never
/// create support faces. Logical fragment identities exclude clipping geometry and semantic digests.</summary>
internal static class MapOccupiedPartitions
{
    internal static MapOccupiedFragment Fragment(string space, MapOccupiedBoundary lower, MapOccupiedBoundary upper,
        IReadOnlyList<string> path) => new(MapPrefabJson.Digest("kemap/occupied-fragment/1", new
        { Space = space, Lower = new[] { lower.OwnerId, lower.Role }, Upper = new[] { upper.OwnerId, upper.Role }, Path = path }), space, lower, upper);

    internal static MapOccupiedBoundary Boundary(MapScopedSurfaces view, string owner, string role) =>
        Boundary(view, owner, role, view.BorrowRecordById(owner));

    internal static MapOccupiedBoundary Boundary(MapScopedSurfaces view, string owner, string role, MapTopologyRecord? record)
    {
        string digest;
        // Space and surface IDs have separate namespaces. A canonical floor/ceiling belongs to its surface,
        // even when an exterior space uses that same text ID. Ancestor-space metadata still names the record.
        if (record is MapSpaceDoc && role is "canonical-floor" or "canonical-ceiling" && view.Surfaces.Any(s => s.Id == owner)) record = null;
        if (record is not null)
            digest = MapPrefabJson.Digest("kemap/occupied-boundary/1", new
            { Record = record, Pose = view.EffectiveContext?.Transform(MapPrefabChildKind.Record, owner)?.Transform });
        else
        {
            var surface = view.Surfaces.FirstOrDefault(s => s.Id == owner);
            digest = MapPrefabJson.Digest("kemap/occupied-boundary/1", new
            {
                Surface = surface,
                Pose = view.EffectiveContext?.Transform(MapPrefabChildKind.Surface, owner)?.Transform,
                Patches = view.Witness.Present.Where(p => p.Key.SurfaceId == owner).OrderBy(p => p.Key).Select(p => p.Value).ToArray()
            });
        }
        return new(owner, role, digest);
    }

    internal static MapSpaceBoundsPart Identify(MapScopedSurfaces view, MapSpaceBoundsPart part,
        MapPreparedPointMembership? prepared = null, bool requireFragment = false, MapMembershipQueryRecords? query = null)
    {
        var lower = part.LowerBoundary ?? ReadBoundary(part.LowerBoundaryId, "canonical-floor");
        var upper = part.UpperBoundary ?? ReadBoundary(part.UpperBoundaryId, part.Upper is null ? "open-top" : "canonical-ceiling");
        bool eager = prepared is not { IsAttached: true } || requireFragment || !CanDeferFragment(part, lower, upper);
        return part with { LowerBoundary = lower, UpperBoundary = upper,
            Fragment = eager ? Fragment(part.SpaceId, lower, upper, part.Path) : null };

        MapOccupiedBoundary ReadBoundary(string owner, string role) =>
            prepared?.Boundary(owner, role) ?? query?.Boundary(owner, role) ?? Boundary(view, owner, role);
    }

    // Only shallow string data below the JSON writer's token ceiling can bypass eager hashing.
    static bool CanDeferFragment(MapSpaceBoundsPart part, MapOccupiedBoundary lower, MapOccupiedBoundary upper) =>
        Small(part.SpaceId) && Small(lower.OwnerId) && Small(upper.OwnerId) && part.Path.All(Small);

    static bool Small(string? text) => text is null || text.Length <= 32_768 &&
        text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') < 0;

    internal static IReadOnlyList<MapSpaceBoundsPart> At(MapScopedSurfaces view, MapExactXz xz,
        IReadOnlyList<MapSpaceBoundsPart> canonical, MapPrismDomain[] prisms, MapPreparedPointMembership? prepared = null,
        int existingColumnParts = 0, MapMembershipQueryRecords? query = null)
    {
        int prismCount = prisms.Length;
        const int roomLimit = MapMembershipWorkLimit.Rooms;
        if (DemandDiagnostics.Check(view, "MapOccupiedPartitions.MaxMembershipRooms.1", MapMembershipWorkLimit.RoomsBudget, 0, prismCount, roomLimit, prismCount > roomLimit, CapacityDemandLifetime.Cumulative)) throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, "capacity exceeded: prism records")
        { Budget = MapMembershipWorkLimit.RoomsBudget, ActualCount = prismCount, Limit = roomLimit };
        var raw = canonical.Select(p => Identify(view, p, prepared, query: query)).ToList();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prism in prisms.OrderBy(p => p.Id, StringComparer.Ordinal)) Add(prism, 0);
        var result = new List<MapSpaceBoundsPart>();
        if (raw.Count != 0)
        {
            var cuts = new MapMembershipColumnCuts(MapMembershipSpaceTree.Read(view), raw);
            foreach (var part in raw) cuts.Carve(view, part, Append);
        }
        return result.AsReadOnly();

        void Append(MapSpaceBoundsPart piece)
        {
            MapMembershipWorkLimit.CheckPart(existingColumnParts + result.Count);
            result.Add(Identify(view, piece, prepared, requireFragment: true));
        }

        void Add(MapPrismDomain prism, int depth)
        {
            if (done.Contains(prism.Id)) return;
            if (DemandDiagnostics.Check(view, "MapOccupiedPartitions.MaxRecordDepth.1", "MaxRecordDepth", 0, depth, view.Scope.Limits.MaxRecordDepth, depth > view.Scope.Limits.MaxRecordDepth, CapacityDemandLifetime.Cumulative, allowanceSource: view.Scope.Limits)) throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, "capacity exceeded: prism parent depth")
            { Budget = "MaxRecordDepth", ActualCount = depth, Limit = view.Scope.Limits.MaxRecordDepth, RecordId = prism.Id, SpaceId = prism.Space.Id };
            if (!visiting.Add(prism.Id)) throw new MapDocumentException(MapDocumentRefusal.SpacePrismParentCycle, "invalid prism parent cycle")
            { RecordId = prism.Id, SpaceId = prism.Space.Id, RelatedRecordId = prism.Parent.Id };
            MapPrismCoverage.RequireStorey(view, prism);
            var space = Space(prism.Space);
            string parentOwner = Owner(Space(prism.Parent));
            if (space.Kind != MapSpaceKind.Room || space.Parent != prism.Parent) throw new MapDocumentException(
                space.Kind != MapSpaceKind.Room ? MapDocumentRefusal.ReferenceKindMismatch : MapDocumentRefusal.SpacePrismParentMismatch,
                "missing geometry: prism parent mismatch")
            {
                RecordId = prism.Id,
                SpaceId = space.Id,
                RelatedRecordId = prism.Parent.Id,
                FieldPath = space.Kind != MapSpaceKind.Room ? "Kind" : "Parent",
                EnumType = space.Kind != MapSpaceKind.Room ? typeof(MapSpaceKind) : null,
                ActualInteger = space.Kind != MapSpaceKind.Room ? (int)space.Kind : null
            };
            foreach (var parent in prisms.Where(p => Owner(Space(p.Space)) == parentOwner)) Add(parent, depth + 1);
            int index = prepared is null ? -1 : Array.IndexOf(prisms, prism);
            if (prepared?.Contains(index, xz) ?? MapPrismGeometry.Compile(view, prism).Contains(xz))
            {
                var parents = raw.Where(p => p.Owner == parentOwner).ToArray();
                if (parents.Length == 0) throw new MapDocumentException(MapDocumentRefusal.SpacePrismParentFootprintMissing, "missing geometry: prism parent footprint")
                { RecordId = prism.Id, SpaceId = prism.Space.Id, RelatedRecordId = prism.Parent.Id };
                var (low, high) = prepared?.Heights(index) ?? MapPrismGeometry.Heights(view, prism);
                foreach (var parent in parents)
                {
                    var lower = MapSpaceGeometry.Max(parent.Lower, low);
                    var upper = parent.Upper is { } top ? MapSpaceGeometry.Min(top, high) : high;
                    if (lower.CompareTo(upper) >= 0) continue;
                    bool parentLow = parent.Lower.CompareTo(low) > 0 || parent.Lower == low && MapSpaceGeometry.Direction(parent.LowerFaces, xz) >= 0;
                    bool parentHigh = parent.Upper is { } ceiling && (ceiling.CompareTo(high) < 0 || ceiling == high && MapSpaceGeometry.Direction(parent.UpperFaces, xz) <= 0);
                    MapMembershipWorkLimit.CheckPart(raw.Count);
                    var lo = parentLow ? parent.LowerBoundary! : ReadBoundary(prism.Id, "prism-lower");
                    var hi = parentHigh ? parent.UpperBoundary! : ReadBoundary(prism.Id, "prism-upper");
                    string owner = Owner(space);
                    var part = new MapSpaceBoundsPart(owner, owner, lower, upper,
                        lo.OwnerId, hi.OwnerId, false)
                    {
                        LowerBoundary = lo,
                        UpperBoundary = hi,
                        LowerFaces = parentLow ? parent.LowerFaces : Array.Empty<MapBoundFace>(),
                        UpperFaces = parentHigh ? parent.UpperFaces : Array.Empty<MapBoundFace>(),
                        AuthoredParent = prism.Parent,
                        Path = Extend(parent.Path, prism.Parent.Id, parent.LowerBoundary!, parent.UpperBoundary!)
                    };
                    raw.Add(Identify(view, part, prepared));
                }
            }
            visiting.Remove(prism.Id); done.Add(prism.Id);
        }
        MapOccupiedBoundary ReadBoundary(string owner, string role) =>
            prepared?.Boundary(owner, role) ?? query?.Boundary(owner, role) ?? Boundary(view, owner, role);
        MapSpaceDoc Space(MapRecordRef reference) => query?.Space(reference) ?? MapSpaceGeometry.Record<MapSpaceDoc>(view, reference);
        string Owner(MapSpaceDoc space) => query?.Owner(space) ?? MapSpaceGeometry.Owner(view, space);
    }

    internal static bool Ancestor(MapScopedSurfaces view, string ancestor, string child) =>
        MapSpaceGeometry.Ancestors(view, OccupiedSpace(view, child)).Skip(1).Any(s => MapSpaceGeometry.Owner(view, s) == ancestor);

    internal static MapSpaceDoc OccupiedSpace(MapScopedSurfaces view, string owner) =>
        view.BorrowRecordById(owner) as MapSpaceDoc
            ?? throw new MapDocumentException(MapDocumentRefusal.ReferenceMissing, "missing geometry: occupied space") { SpaceId = owner };

    static IReadOnlyList<string> Extend(IReadOnlyList<string> path, string space, MapOccupiedBoundary lower, MapOccupiedBoundary upper) =>
        Array.AsReadOnly(path.Concat(new[] { space, lower.OwnerId, lower.Role, upper.OwnerId, upper.Role }).ToArray());


    internal static IReadOnlyList<MapOccupiedPiece> Pieces(MapScopedSurfaces view, string spaceId,
        MapExactXz min, MapExactXz max, MapRefinementLimits limits) => Build(view, min, max, limits, carve: true)
        .Where(p => p.SpaceId == spaceId).ToArray();

    internal static IReadOnlyList<MapOccupiedPiece> Build(MapScopedSurfaces view, MapExactXz min, MapExactXz max,
        MapRefinementLimits limits, bool carve)
    {
        var result = BuildWide(view, min, max, limits, carve);
        if (result.Status != MapRefinementStatus.Complete) throw Refusal(result.Status, result.Detail, result.Finding!);
        return result.Pieces;
    }

    internal static MapOccupiedPartitionResult BuildWide(MapScopedSurfaces view, MapExactXz min, MapExactXz max,
        MapRefinementLimits limits, bool carve, MapWaterWorkMeter? meter = null, MapOccupiedClipWork? clips = null)
    {
        try { return new(MapRefinementStatus.Complete, BuildCore(view, min, max, limits, carve, meter, clips ?? new()), null, view.ReadWitness); }
        catch (Exception error) when (error is MapDocumentException or MapExactOverflowException or OverflowException)
        {
            var status = error is MapDocumentException capacity && MapGeometryRefusals.Capacity(capacity)
                ? MapRefinementStatus.CapacityExceeded : MapCommonRefinement.NotRepresentable(error) ||
                    error is MapDocumentException numeric && MapGeometryRefusals.Representability(numeric)
                    ? MapRefinementStatus.NotRepresentable : MapRefinementStatus.MissingGeometry;
            return new(status, [], error.Message, view.ReadWitness)
            {
                Finding = error is MapDocumentException refusal ? MapDocumentFinding.FromException(refusal)
                : new(MapDocumentRefusal.GeometryNotRepresentable, error.Message) { Operation = nameof(BuildWide) }
            };
        }
    }

    static IReadOnlyList<MapOccupiedPiece> BuildCore(MapScopedSurfaces view, MapExactXz min, MapExactXz max,
        MapRefinementLimits limits, bool carve, MapWaterWorkMeter? meter, MapOccupiedClipWork clips)
    {
        if (!view.Witness.Complete) throw new MapDocumentException(MapDocumentRefusal.AcquisitionIncomplete, "missing geometry: occupied partition acquisition")
        { AcquireStatus = view.Status };
        var records = MapSpaceGeometry.Records(view).ToArray();
        var domains = records.OfType<MapPrismDomain>().ToArray();
        long domainVertices = 0;
        const int roomLimit = MapMembershipWorkLimit.Rooms;
        bool roomRefusal = DemandDiagnostics.Check(view, "MapOccupiedPartitions.MaxMembershipRooms.2", MapMembershipWorkLimit.RoomsBudget, 0,
            domains.Length, roomLimit, domains.Length > roomLimit, CapacityDemandLifetime.Cumulative);
        bool refused = roomRefusal;
        if (!refused)
        {
            domainVertices = domains.Sum(MapPrismGeometry.Cost);
            refused = DemandDiagnostics.Check(view, "MapOccupiedPartitions.PrismVertices.1", "MaxRefinementVertices", 0,
                domainVertices, limits.MaxRefinementVertices, domainVertices > limits.MaxRefinementVertices, allowanceSource: limits);
        }
        if (refused) throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, "capacity exceeded: prism records or vertices")
        {
            Budget = roomRefusal ? MapMembershipWorkLimit.RoomsBudget : "MaxRefinementVertices",
            ActualCount = roomRefusal ? domains.Length : domainVertices,
            Limit = roomRefusal ? roomLimit : limits.MaxRefinementVertices
        };
        var footprints = records.OfType<MapSpaceFootprint>().ToArray();
        using var contextPreparation = MapPrismValidationWorkspace.Admission?.BeginPreparation();
        var prepared = MapFootprintCoveragePreparation.Prepare(view, footprints, min, max, limits, meter);
        if (prepared.Context is not { } context) throw MapDocumentRefusalFactory.FromFinding(
            prepared.Finding! with { RefinementStatus = MapRefinementStatus.CapacityExceeded, InvalidPrefixSuppressed = true }, "capacity exceeded: " + prepared.Refusal);
        var raw = new List<MapOccupiedPiece>();
        var parentIndexes = new Dictionary<string, (MapOccupiedPiece[] Parents, MapWaterPolygons.Bounds[] Bounds)>(StringComparer.Ordinal);
        var vertices = new Dictionary<List<MapOccupiedPiece>, long>();
        var work = new MapWaterWorkBudget(limits.MaxPairChecks, compile: false, meter?.Pairs, limits);
        using var refinedCells = !carve && meter is null && footprints.Length > 1 ? new MapOccupiedFootprintCells() : null;
        foreach (var footprint in footprints)
        {
            var space = MapSpaceGeometry.Record<MapSpaceDoc>(view, footprint.Space);
            MapOccupiedBoundary? floorBoundary = null, topBoundary = null;
            string? occupiedOwner = null, fragment = null;
            foreach (int cell in footprint.SlotCells)
            {
                using var cellWorkspace = MapPrismValidationWorkspace.FootprintCell(view, footprint, cell);
                var cellKey = new MapOccupiedFootprintCells.Key(footprint.Lattice, cell, footprint.Space, footprint.Lower, footprint.Upper);
                if (refinedCells is not null && refinedCells.TryGet(cellKey, out var cached))
                {
                    using var cachedWorkspace = MapPrismValidationWorkspace.Kernel(cached.KernelVertices, cached.KernelRows);
                    for (int i = cached.First; i < cached.End; i++) PublishFootprint(raw[i]);
                    continue;
                }
                var authored = MapEffectiveGeometry.CellPolygon(view, footprint.Lattice, cell);
                var polygon = MapWideRefinementGeometry.Normalize(authored.Select(MapWideXz.From));
                var extent = MapEffectiveGeometry.Bounds(authored);
                if (extent.MaxX.CompareTo(min.X) <= 0 || extent.MinX.CompareTo(max.X) >= 0 ||
                    extent.MaxZ.CompareTo(min.Z) <= 0 || extent.MinZ.CompareTo(max.Z) >= 0) continue;
                var rect = extent;
                var lower = MapCommonRefinement.BoundFaces(context, footprint, footprint.Lower, new(rect.MinX, rect.MinZ), new(rect.MaxX, rect.MaxZ), limits);
                var upper = footprint.Upper.Kind == MapBoundKind.OpenTop ? null :
                    MapCommonRefinement.BoundFaces(context, footprint, footprint.Upper, new(rect.MinX, rect.MinZ), new(rect.MaxX, rect.MaxZ), limits);
                Require(lower); if (upper is not null) Require(upper);
                long kernelVertices = checked(4L + 3L * (lower.Faces.Count + (upper?.Faces.Count ?? 0)));
                long kernelRows = Math.Min(limits.MaxRefinementFaces, checked((long)lower.Faces.Count * (upper?.Faces.Count ?? 1)));
                using var refinementWorkspace = MapPrismValidationWorkspace.Kernel(kernelVertices, kernelRows);
                MapOccupiedFootprintCells.CountRefinement();
                var refined = MapCommonRefinement.RefineWide(lower.Faces, upper?.Faces, polygon, limits, budget: meter is null ? null : work);
                if (refined.Status != MapRefinementStatus.Complete) throw Refusal(refined.Status, refined.Detail, refined.Finding!);
                if (!refined.LowerArea.Equals(refined.CellArea) || upper is not null && !refined.UpperArea!.Value.Equals(refined.CellArea))
                    throw new MapDocumentException(MapDocumentRefusal.PatchUnavailable, "missing geometry: canonical occupied bounds")
                    {
                        RecordId = footprint.Id,
                        SpaceId = footprint.Space.Id,
                        Patch = footprint.Lattice,
                        FieldPath = !refined.LowerArea.Equals(refined.CellArea) ? "Lower" : "Upper"
                    };
                int first = raw.Count;
                foreach (var face in refined.Faces)
                {
                    using var candidate = MapPrismValidationWorkspace.RawCandidate(face.Polygon.Count);
                    MapPrismValidationWorkspace.PublishRaw(candidate, face.Polygon.Count);
                    var lo = floorBoundary ??= Boundary(view, footprint.Lower.SurfaceId ?? footprint.Lower.Opening!.Id, "canonical-floor");
                    var hi = topBoundary ??= Boundary(view, footprint.Upper.SurfaceId ?? footprint.Upper.Opening?.Id ?? "open-top",
                        upper is null ? "open-top" : "canonical-ceiling");
                    string owner = occupiedOwner ??= MapSpaceGeometry.Owner(view, space);
                    var lowerFace = lower.Faces.Single(f => f.Key == face.Lower);
                    var upperFaces = face.Upper is { } key ? new[] { upper!.Faces.Single(f => f.Key == key) } : null;
                    fragment ??= Fragment(owner, lo, hi, []).Id;
                    Add(raw, new(owner, fragment, lo, hi, MapWideRefinementGeometry.Normalize(face.Polygon), new[] { lowerFace }, upperFaces, null, null));
                }
                refinedCells?.Remember(cellKey, new(first, raw.Count, kernelVertices, kernelRows));
            }
        }
        refinedCells?.Dispose();

        void PublishFootprint(MapOccupiedPiece piece)
        {
            using var candidate = MapPrismValidationWorkspace.RawCandidate(piece.Polygon.Count);
            MapPrismValidationWorkspace.PublishRaw(candidate, piece.Polygon.Count);
            Add(raw, piece);
        }
        // Raw pieces own their bound-face arrays. The rooms and later validation no longer consume the context.
        contextPreparation?.Dispose();
        var prisms = records.OfType<MapPrismDomain>().ToArray();
        var done = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prism in prisms.OrderBy(p => p.Id, StringComparer.Ordinal)) Room(prism, 0);
        if (!carve) return raw.AsReadOnly();
        var children = new Dictionary<int, List<MapOccupiedPiece>>();
        var ancestry = new Dictionary<(string, string), bool>();
        foreach (var (a, b) in MapWaterBoundsSweep.Pairs(raw.Select(p => MapWaterPolygons.Bounds.Of(p.Polygon)).ToArray(), false, work))
        {
            if (raw[a].SpaceId == raw[b].SpaceId) continue;
            if (IsAncestor(raw[a].SpaceId, raw[b].SpaceId)) Candidate(a, raw[b]);
            if (IsAncestor(raw[b].SpaceId, raw[a].SpaceId)) Candidate(b, raw[a]);
        }
        var result = new List<MapOccupiedPiece>();
        for (int index = 0; index < raw.Count; index++)
        {
            var part = raw[index];
            var pieces = new List<MapOccupiedPiece> { part };
            foreach (var child in (children.GetValueOrDefault(index) ?? []).OrderBy(p => p.SpaceId, StringComparer.Ordinal).ThenBy(p => p.Polygon[0]))
            {
                var next = new List<MapOccupiedPiece>();
                foreach (var piece in pieces)
                {
                    work.Charge(1);
                    var inside = Intersect(piece.Polygon, child.Polygon, clips);
                    if (!Positive(inside)) { Add(next, piece); continue; }
                    if (child.UpperFaces is not null || child.UpperPlane is not null)
                        inside = Clip(inside, p => Height(child, p, true).Subtract(Height(piece, p, false)));
                    if (piece.UpperFaces is not null || piece.UpperPlane is not null)
                        inside = Clip(inside, p => Height(piece, p, true).Subtract(Height(child, p, false)));
                    if (!Positive(inside) ||
                        (child.UpperFaces is not null || child.UpperPlane is not null) && !inside.Any(p => Height(child, p, true).CompareTo(Height(piece, p, false)) > 0) ||
                        (piece.UpperFaces is not null || piece.UpperPlane is not null) && !inside.Any(p => Height(piece, p, true).CompareTo(Height(child, p, false)) > 0))
                    { Add(next, piece); continue; }
                    foreach (var outside in Difference(piece.Polygon, inside, clips)) Add(next, piece with { Polygon = outside });
                    var below = Clip(inside, p => Height(child, p, false).Subtract(Height(piece, p, false)));
                    if (Positive(below) && below.Any(p => Height(child, p, false).CompareTo(Height(piece, p, false)) > 0)) Add(next, Make(piece.SpaceId, piece.LowerBoundary, child.LowerBoundary, below,
                        piece.LowerFaces, child.LowerFaces, piece.LowerPlane, child.LowerPlane, piece.Path) with
                    { AuthoredParent = piece.AuthoredParent });
                    if (child.UpperFaces is not null || child.UpperPlane is not null)
                    {
                        var above = piece.UpperFaces is null && piece.UpperPlane is null ? inside :
                            Clip(inside, p => Height(piece, p, true).Subtract(Height(child, p, true)));
                        if (Positive(above) && (piece.UpperFaces is null && piece.UpperPlane is null || above.Any(p => Height(piece, p, true).CompareTo(Height(child, p, true)) > 0))) Add(next, Make(piece.SpaceId, child.UpperBoundary, piece.UpperBoundary, above,
                            child.UpperFaces ?? [], piece.UpperFaces, child.UpperPlane, piece.UpperPlane, piece.Path) with
                        { AuthoredParent = piece.AuthoredParent });
                    }
                }
                pieces = next;
            }
            foreach (var piece in pieces) Add(result, piece);
        }
        return result.Select(piece =>
        {
            var polygon = Clip(piece.Polygon, p => p.X.Subtract(W(min.X)));
            polygon = Clip(polygon, p => W(max.X).Subtract(p.X));
            polygon = Clip(polygon, p => p.Z.Subtract(W(min.Z)));
            polygon = Clip(polygon, p => W(max.Z).Subtract(p.Z));
            return piece with { Polygon = MapWideRefinementGeometry.Normalize(polygon) };
        }).Where(p => Positive(p.Polygon)).ToArray();

        bool IsAncestor(string parent, string child)
        {
            if (!ancestry.TryGetValue((parent, child), out bool result)) ancestry[(parent, child)] = result = Ancestor(view, parent, child);
            return result;
        }
        void Candidate(int index, MapOccupiedPiece piece)
        {
            if (!children.TryGetValue(index, out var candidates)) children[index] = candidates = new();
            candidates.Add(piece);
        }
        void Add(List<MapOccupiedPiece> target, MapOccupiedPiece piece)
        {
            piece = piece with { Polygon = MapWideRefinementGeometry.Normalize(piece.Polygon) };
            long count = vertices.GetValueOrDefault(target) + piece.Polygon.Count;
            if (DemandDiagnostics.Check(view, "MapOccupiedPartitions.MaxRefinementFaces.1", "MaxRefinementFaces", target.Count, 1, limits.MaxRefinementFaces, target.Count >= limits.MaxRefinementFaces, CapacityDemandLifetime.Cumulative, allowanceSource: limits) || DemandDiagnostics.Check(view, "MapOccupiedPartitions.MaxRefinementVertices.1", "MaxRefinementVertices", 0, count, limits.MaxRefinementVertices, count > limits.MaxRefinementVertices, CapacityDemandLifetime.Cumulative, allowanceSource: limits))
                throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, "capacity exceeded: occupied pieces")
                {
                    Budget = target.Count >= limits.MaxRefinementFaces ? "MaxRefinementFaces" : "MaxRefinementVertices",
                    ActualCount = target.Count >= limits.MaxRefinementFaces ? target.Count + 1L : count,
                    Limit = target.Count >= limits.MaxRefinementFaces ? limits.MaxRefinementFaces : limits.MaxRefinementVertices,
                    SpaceId = piece.SpaceId
                };
            vertices[target] = count;
            target.Add(piece);
            if (ReferenceEquals(target, raw))
            {
                MapPrismValidationWorkspace.AddedRawPiece(piece.Polygon.Count);
                if (parentIndexes.Remove(piece.SpaceId)) MapPrismValidationWorkspace.InvalidateIndex(piece.SpaceId);
            }
        }
        // The owner's pieces in raw order with their bounds, rebuilt only after raw gains a piece of that owner.
        (MapOccupiedPiece[] Parents, MapWaterPolygons.Bounds[] Bounds) ParentIndex(string owner)
        {
            if (parentIndexes.TryGetValue(owner, out var cached)) return cached;
            MapPrismValidationWorkspace.PartitionIndex(owner, raw.Count(p => p.SpaceId == owner));
            var parents = raw.Where(p => p.SpaceId == owner).ToArray();
            var bounds = parents.Select(p => MapWaterPolygons.Bounds.Of(p.Polygon)).ToArray();
            return parentIndexes[owner] = (parents, bounds);
        }
        void Room(MapPrismDomain prism, int depth)
        {
            if (done.Contains(prism.Id)) return;
            if (DemandDiagnostics.Check(view, "MapOccupiedPartitions.MaxRecordDepth.2", "MaxRecordDepth", 0, depth, view.Scope.Limits.MaxRecordDepth, depth > view.Scope.Limits.MaxRecordDepth, CapacityDemandLifetime.Cumulative, allowanceSource: view.Scope.Limits)) throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, "capacity exceeded: prism depth")
            { Budget = "MaxRecordDepth", ActualCount = depth, Limit = view.Scope.Limits.MaxRecordDepth, RecordId = prism.Id, SpaceId = prism.Space.Id };
            if (!visiting.Add(prism.Id)) throw new MapDocumentException(MapDocumentRefusal.SpacePrismParentCycle, "invalid prism parent cycle")
            { RecordId = prism.Id, SpaceId = prism.Space.Id, RelatedRecordId = prism.Parent.Id };
            MapPrismCoverage.RequireStorey(view, prism);
            var space = MapSpaceGeometry.Record<MapSpaceDoc>(view, prism.Space);
            string parentOwner = MapSpaceGeometry.Owner(view, MapSpaceGeometry.Record<MapSpaceDoc>(view, prism.Parent));
            if (space.Kind != MapSpaceKind.Room || space.Parent != prism.Parent) throw new MapDocumentException(
                space.Kind != MapSpaceKind.Room ? MapDocumentRefusal.ReferenceKindMismatch : MapDocumentRefusal.SpacePrismParentMismatch,
                "missing geometry: prism parent mismatch")
            {
                RecordId = prism.Id,
                SpaceId = space.Id,
                RelatedRecordId = prism.Parent.Id,
                FieldPath = space.Kind != MapSpaceKind.Room ? "Kind" : "Parent",
                EnumType = space.Kind != MapSpaceKind.Room ? typeof(MapSpaceKind) : null,
                ActualInteger = space.Kind != MapSpaceKind.Room ? (int)space.Kind : null
            };
            foreach (var parent in prisms.Where(p => MapSpaceGeometry.Owner(view, MapSpaceGeometry.Record<MapSpaceDoc>(view, p.Space)) == parentOwner)) Room(parent, depth + 1);
            using var roomPreparation = MapPrismValidationWorkspace.Admission?.BeginPreparation();
            MapPrismValidationWorkspace.ReserveContext(MapPrismPreparationCapacity.DomainBytes(prism));
            MapWaterDomain domain;
            using (var compilerWorkspace = MapPrismValidationWorkspace.DomainKernel(view, prism))
                domain = MapPrismGeometry.Compile(view, prism);
            var (lower, upper) = MapPrismGeometry.Heights(view, prism);
            var lo = Boundary(view, prism.Id, "prism-lower"); var hi = Boundary(view, prism.Id, "prism-upper");
            var (parents, parentBounds) = ParentIndex(parentOwner);
            // Every convex part is prepared before the first parent, as released. A piece-bounds index
            // then gives, in the released parent, piece and part order, only the pieces whose bounds overlap a parent.
            // The others share no positive area. Each visited pair is charged once.
            MapOccupiedFloorShare? floorShare = null;
            string? roomOwner = null;
            (IReadOnlyList<MapWideXz> Polygon, MapWaterPolygons.Bounds Bounds, bool Rectangle)[][] parts;
            using (var partsWorkspace = MapPrismValidationWorkspace.Kernel(MapPrismPreparationCapacity.LargestPiece(prism), parents.Length))
            {
                if (parents.Length != 0) MapPrismValidationWorkspace.ReserveContext(MapPrismPreparationCapacity.ConvexPartsBytes(domain));
                parts = parents.Length == 0 ? [] : Enumerable.Range(0, domain.Pieces.Count)
                    .Select(i => domain.ConvexParts(i, work).Select(c =>
                    {
                        var extent = MapWaterPolygons.Bounds.Of(c);
                        return (Polygon: c, Bounds: extent, Rectangle: !carve && MapOccupiedFloorShare.IsRectangle(c, extent));
                    }).ToArray()).ToArray();
            }
            using var near = new MapPrismRoomCandidates(domain, parentBounds);
            for (int k = 0; k < parents.Length; k++)
                foreach (int i in near.Pieces(k))
                    foreach (var (convex, extent, rectangle) in parts[i])
                    {
                        if (!parentBounds[k].OverlapsOpen(extent)) continue;
                        var parent = parents[k];
                        using var clippingWorkspace = MapPrismValidationWorkspace.Kernel(checked(parent.Polygon.Count + convex.Count + 4L));
                        work.Charge(1);
                        if (!carve && rectangle && lower.CompareTo(upper) < 0 &&
                            MapOccupiedFloorShare.CoversFlatFloor(extent, parentBounds[k], parent, out var floor) && floor.CompareTo(upper) < 0)
                        {
                            using var candidate = MapPrismValidationWorkspace.RawCandidate(parent.Polygon.Count);
                            floorShare ??= new(prism.Parent, lo, hi, lower, upper);
                            roomOwner ??= MapSpaceGeometry.Owner(view, space);
                            var shared = floorShare.Reuse(roomOwner, parent, floor);
                            MapPrismValidationWorkspace.PublishRaw(candidate, parent.Polygon.Count);
                            Add(raw, shared);
                            continue;
                        }
                        var polygon = Intersect(parent.Polygon, convex, clips);
                        if (!Positive(polygon)) continue;
                        foreach (bool parentLow in new[] { true, false })
                        {
                            var bottom = Clip(polygon, p => parentLow ? Height(parent, p, false).Subtract(W(lower)) : W(lower).Subtract(Height(parent, p, false)));
                            if (!Positive(bottom)) continue;
                            // When equal throughout, the canonical boundary owns the tie, as point membership does.
                            if (!parentLow && bottom.All(p => Height(parent, p, false).CompareTo(W(lower)) == 0)) continue;
                            foreach (bool parentHigh in new[] { true, false })
                            {
                                bool open = parent.UpperFaces is null && parent.UpperPlane is null;
                                if (open && parentHigh) continue;
                                var clipped = open ? bottom : Clip(bottom, p => parentHigh ? W(upper).Subtract(Height(parent, p, true)) : Height(parent, p, true).Subtract(W(upper)));
                                if (!Positive(clipped) || !open && !parentHigh && clipped.All(p => Height(parent, p, true).CompareTo(W(upper)) == 0)) continue;
                                using var candidate = MapPrismValidationWorkspace.RawCandidate(clipped.Count);
                                var piece = Make(roomOwner ??= MapSpaceGeometry.Owner(view, space), parentLow ? parent.LowerBoundary : lo, parentHigh ? parent.UpperBoundary : hi,
                                    clipped, parentLow ? parent.LowerFaces : [], parentHigh ? parent.UpperFaces : null,
                                    parentLow ? parent.LowerPlane : lower, parentHigh ? parent.UpperPlane : upper,
                                    Extend(parent.Path, prism.Parent.Id, parent.LowerBoundary, parent.UpperBoundary)) with
                                { AuthoredParent = prism.Parent };
                                clipped = Clip(clipped, p => Height(piece, p, true).Subtract(Height(piece, p, false)));
                                if (Positive(clipped) && clipped.Any(p => Height(piece, p, true).CompareTo(Height(piece, p, false)) > 0))
                                {
                                    MapPrismValidationWorkspace.PublishRaw(candidate, clipped.Count);
                                    Add(raw, piece with { Polygon = clipped });
                                }
                            }
                        }
                    }
            visiting.Remove(prism.Id); done.Add(prism.Id);
        }
    }

    static MapOccupiedPiece Make(string space, MapOccupiedBoundary lower, MapOccupiedBoundary upper, IReadOnlyList<MapWideXz> polygon,
        IReadOnlyList<MapBoundFace> lowerFaces, IReadOnlyList<MapBoundFace>? upperFaces, MapExactValue? lowerPlane, MapExactValue? upperPlane,
        IReadOnlyList<string> path) => new(space, Fragment(space, lower, upper, path).Id, lower, upper,
            MapWideRefinementGeometry.Normalize(polygon), lowerFaces, upperFaces, lowerPlane, upperPlane)
        { Path = path };
    internal static bool Positive(IReadOnlyList<MapWideXz> polygon) => polygon.Count >= 3 && MapEffectiveGeometry.AreaWide(polygon).Sign != 0;
    // Parent partition algorithms select an upper height only after establishing a finite top.
    internal static MapWideRational Height(MapOccupiedPiece piece, MapWideXz point, bool upper) => upper ? piece.Top(point)
        ?? throw new InvalidOperationException("open top has no plane") : piece.Bottom(point);
    internal static List<MapWideXz> Clip(IReadOnlyList<MapWideXz> polygon, Func<MapWideXz, MapWideRational> distance)
    {
        var result = new List<MapWideXz>();
        if (polygon.Count == 0) return result;
        var previous = polygon[^1]; var before = distance(previous);
        foreach (var current in polygon)
        {
            var after = distance(current);
            if ((before.Sign < 0) != (after.Sign < 0))
            {
                var t = before.Divide(before.Subtract(after));
                result.Add(new(previous.X.Add(current.X.Subtract(previous.X).Multiply(t)),
                    previous.Z.Add(current.Z.Subtract(previous.Z).Multiply(t))));
            }
            if (after.Sign >= 0) result.Add(current);
            previous = current; before = after;
        }
        return result.Distinct().ToList();
    }
    internal static List<MapWideXz> Intersect(IReadOnlyList<MapWideXz> a, IReadOnlyList<MapWideXz> b, MapOccupiedClipWork? work = null) =>
        MapEffectiveGeometry.Intersect(a, b, work?.For(a.Count, b.Count));
    internal static IEnumerable<IReadOnlyList<MapWideXz>> Difference(IReadOnlyList<MapWideXz> polygon, IReadOnlyList<MapWideXz> clip,
        MapOccupiedClipWork? work = null)
    {
        work = work?.For(polygon.Count, clip.Count);
        var remaining = polygon.ToList();
        for (int i = 0; i < clip.Count && remaining.Count != 0; i++)
        {
            var a = clip[i]; var b = clip[(i + 1) % clip.Count];
            work?.Charge(remaining.Count);
            var outside = Clip(remaining, p => MapWaterPolygons.Cross(a, b, p).Negate());
            if (Positive(outside)) yield return outside;
            work?.Charge(remaining.Count);
            remaining = Clip(remaining, p => MapWaterPolygons.Cross(a, b, p));
        }
    }
    internal static MapDocumentException Refusal(MapRefinementStatus status, string? detail, MapDocumentFinding finding) =>
        MapDocumentRefusalFactory.FromFinding(finding with { RefinementStatus = status, InvalidPrefixSuppressed = true }, status switch
        {
            MapRefinementStatus.CapacityExceeded => "capacity exceeded: " + detail,
            MapRefinementStatus.NotRepresentable => "not representable: " + detail,
            _ => "missing geometry: " + detail
        });
    static void Require(MapBoundFaceSet bound)
    { if (bound.Status != MapRefinementStatus.Complete) throw Refusal(bound.Status, bound.Detail, bound.Finding!); }
    static MapWideRational W(MapExactValue value) => MapWideRational.From(value);
}
