using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>One immutable, view-bound compilation of the union of demanded slot cells.</summary>
internal sealed class MapBoundFaceContext
{
    readonly IReadOnlyDictionary<MapPatchKey, Entry> _entries;
    readonly IReadOnlyDictionary<MapRecordRef, OpeningEntry> _openings;
    readonly IReadOnlyDictionary<MapPatchKey, MapValidatedSurfacePatch> _validated;
    internal MapScopedSurfaces View { get; }
    internal MapBoundFaceWork? Work { get; }
    internal MapWaterWorkMeter? WaterMeter { get; }

    MapBoundFaceContext(MapScopedSurfaces view, Dictionary<MapPatchKey, Entry> entries,
        Dictionary<MapRecordRef, OpeningEntry> openings, Dictionary<MapPatchKey, MapValidatedSurfacePatch> validated,
        MapBoundFaceWork? work, MapWaterWorkMeter? meter)
    {
        View = view;
        Work = work;
        WaterMeter = meter;
        _entries = new ReadOnlyDictionary<MapPatchKey, Entry>(entries);
        _openings = new ReadOnlyDictionary<MapRecordRef, OpeningEntry>(openings);
        _validated = new ReadOnlyDictionary<MapPatchKey, MapValidatedSurfacePatch>(validated);
    }

    sealed record Entry(MapSlotCellMask Mask, MapCompiledPatch LocalCompiled, MapCompiledPatch Compiled,
        IReadOnlyDictionary<int, IReadOnlyList<MapBoundFace>> Cells, IReadOnlyDictionary<MapFaceKey, MapCompiledFace> ByKey);

    [ThreadStatic] static long t_preparations;

    /// <summary>Contexts prepared on the calling thread, counted at preparation. A caller reusing one supplied context
    /// prepares none.</summary>
    internal static long ThreadPreparations => t_preparations;
    sealed record OpeningEntry(MapPatchKey Patch, MapSlotCellMask Mask,
        IReadOnlyDictionary<int, IReadOnlyList<MapBoundFace>> Cells);
    sealed class Pending
    {
        internal readonly ulong[] Words = new ulong[64];
        internal long PhysicalFaces;
        internal MapValidatedSurfacePatch Validated { get; }
        internal MapSurfaceRef Surface => Validated.Surface;
        internal MapSurfacePatch Patch => Validated.Patch;
        internal Pending(MapValidatedSurfacePatch validated) => Validated = validated;
        internal bool Contains(int slot) => (Words[slot / 64] & (1UL << (slot % 64))) != 0;
        internal void Add(int slot) => Words[slot / 64] |= 1UL << (slot % 64);
        internal IEnumerable<int> Cells()
        {
            for (int word = 0; word < Words.Length; word++)
                for (int bit = 0; bit < 64; bit++)
                    if ((Words[word] & (1UL << bit)) != 0) yield return word * 64 + bit;
        }
    }

    sealed record PendingOpening(MapHorizontalOpening Record, SortedSet<int> Cells);

    internal static MapBoundFaceContext? Prepare(MapScopedSurfaces view, IEnumerable<MapCellDemand> demands,
        int maxPatches, long maxFaces, MapBoundFaceWork? work, out string? refusal) =>
        PrepareBounds(view, demands.Select(d => new MapBoundFaceDemand(d, null)), maxPatches, maxFaces, work, out refusal);

    internal static MapBoundFaceContext? PrepareBounds(MapScopedSurfaces view, IEnumerable<MapBoundFaceDemand> demands,
        int maxPatches, long maxFaces, MapBoundFaceWork? work, out string? refusal, MapBoundPreparation? preparation = null,
        Func<MapValidatedSurfacePatch, MapSlotCellMask, MapCompiledPatch>? compile = null, Action<long>? chargeOpeningFaces = null, MapCapacityDemandOrigin? faceOrigin = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        using var admitted = (Scene.MapSceneAdmission.Current ?? view.Scope.SceneAdmission)?.Enter();
        ArgumentNullException.ThrowIfNull(demands);
        preparation?.RequireView(view);
        if (maxPatches < 0 || maxFaces < 0) throw new ArgumentOutOfRangeException(nameof(maxPatches));
        preparation ??= new(view, new(MaxContextPatches: maxPatches), work);
        t_preparations++;
        if (work is not null) work.ContextsPrepared++;
        refusal = null;
        var pending = new SortedDictionary<MapPatchKey, Pending>();
        var pendingOpenings = new Dictionary<MapRecordRef, PendingOpening>();
        long count = 0;
        foreach (MapBoundFaceDemand boundDemand in demands)
        {
            // Drain phase 1 after refusal. Do not allocate masks or count any further context work.
            refusal ??= preparation.Refusal;
            if (refusal is not null) continue;
            MapCellDemand demand = boundDemand.Cell;
            if (demand.SlotCell is < 0 or >= 4096) throw new ArgumentOutOfRangeException(nameof(demands));
            if (!pending.TryGetValue(demand.Patch, out Pending? entry))
            {
                MapSurfaceRef? surface = view.Surfaces.FirstOrDefault(s => s.Id == demand.Patch.SurfaceId);
                MapPatchStatus status = default;
                if (surface is null || !view.TryAcquiredPatch(demand.Patch, out MapSurfacePatch? patch, out status) || patch is null)
                    throw new MapDocumentException(surface is null ? MapDocumentRefusal.ReferenceMissing : MapDocumentRefusal.PatchUnavailable,
                        $"context demand patch {demand.Patch}: unavailable")
                    { SurfaceId = demand.Patch.SurfaceId, Patch = demand.Patch, PatchStatus = surface is null ? null : status, Operation = nameof(PrepareBounds) };
                MapValidatedSurfacePatch? validatedPatch = preparation.ValidatedPatch(surface, patch);
                if (validatedPatch is null) { refusal = preparation.Refusal; continue; }
                MapPrismValidationWorkspace.ReserveContext(1024);
                entry = new(validatedPatch);
                pending.Add(demand.Patch, entry);
            }
            bool freshCell = !entry.Contains(demand.SlotCell);
            long faces = freshCell ? MapSurfaceCompiler.CountFaces(entry.Surface, entry.Patch, demand.SlotCell) : 0;
            long physicalFaces = faces;
            entry.PhysicalFaces = checked(entry.PhysicalFaces + faces);
            PendingOpening? requested = null;
            MapHorizontalOpening? opening = null;
            bool freshOpeningCell = false;
            if (boundDemand.Opening is { } reference)
            {
                pendingOpenings.TryGetValue(reference, out requested);
                if (requested is not null) opening = requested.Record;
                else if (view.TryRecord(reference, out MapTopologyRecord? record, out _, borrow: true) &&
                    record is MapHorizontalOpening found) opening = found;
                if (opening is null || opening.Patch != demand.Patch || !opening.SlotCells.Contains(demand.SlotCell))
                    throw new MapDocumentException(opening is null ? MapDocumentRefusal.ReferenceMissing :
                        opening.Patch != demand.Patch ? MapDocumentRefusal.AuthoredOwnershipMismatch : MapDocumentRefusal.SpaceOpeningOwnershipInvalid,
                        "context demand opening is unavailable or does not own the cell")
                    {
                        RecordId = reference.Id,
                        Patch = demand.Patch,
                        SlotCell = demand.SlotCell,
                        Operation = nameof(PrepareBounds),
                        ActualAnchor = opening is not null && opening.Patch != demand.Patch ? opening.Patch : null
                    };
                freshOpeningCell = requested is null || !requested.Cells.Contains(demand.SlotCell);
                if (freshOpeningCell) faces = checked(faces + OpeningFaceCount(entry.Patch, demand.SlotCell));
            }
            if (!freshCell && !freshOpeningCell) continue;
            try { count = checked(count + faces); }
            catch (OverflowException)
            { preparation.RecordContextCapacity("MaxContextFaces", null, maxFaces, demand.Patch); refusal = "context faces"; continue; }
            if (work is not null) work.ContextFacesCounted = count;
            bool exceeded = count > maxFaces;
            if (faceOrigin is { } origin)
                origin.Report(preparation, "MapBoundFaceContext.MaxContextFaces.1", count, CapacityDemandLifetime.Inventory);
            else DemandDiagnostics.Check(preparation, "MapBoundFaceContext.MaxContextFaces.1", "MaxContextFaces", 0, count, maxFaces, exceeded, CapacityDemandLifetime.Inventory,
                allowanceSource: preparation is { } contextPreparation && contextPreparation.Limits.MaxContextFaces == maxFaces ? contextPreparation.Limits : null);
            if (exceeded || DemandDiagnostics.Check(preparation, "MapBoundFaceContext.MaxFacesPerPatch", "MaxFacesPerPatch", entry.PhysicalFaces - physicalFaces, physicalFaces, MapSurfaceCompiler.MaxFacesPerPatch, entry.PhysicalFaces > MapSurfaceCompiler.MaxFacesPerPatch, CapacityDemandLifetime.Inventory))
            {
                preparation.RecordContextCapacity(count > maxFaces ? "MaxContextFaces" : "MaxFacesPerPatch",
                    count > maxFaces ? count : entry.PhysicalFaces, count > maxFaces ? maxFaces : MapSurfaceCompiler.MaxFacesPerPatch, demand.Patch);
                refusal = "context faces"; continue;
            }

            entry.Add(demand.SlotCell);
            if (freshOpeningCell)
            {
                // Each stored opening cell has charged plane faces. No unrelated owner is compiled.
                if (requested is null)
                {
                    requested = new(opening!, new());
                    pendingOpenings.Add(boundDemand.Opening!, requested);
                }
                requested.Cells.Add(demand.SlotCell);
            }
        }
        // A face-free phase-1 refusal may finish without yielding any demand.
        refusal ??= preparation.Refusal;
        if (refusal is not null) return null;
        // Face-free bounds also retain their phase-1 validation evidence for subsequent reads.
        var validated = preparation.ValidatedPatches.ToDictionary(p => p.Patch.Key);
        var entries = new Dictionary<MapPatchKey, Entry>();
        var openings = new Dictionary<MapRecordRef, OpeningEntry>();
        foreach (var (key, pendingEntry) in pending)
        {
            validated[key] = pendingEntry.Validated;
            MapSlotCellMask mask = MapSlotCellMask.Of(pendingEntry.Cells());
            MapCompiledPatch compiled;
            try { compiled = compile is null ? MapSurfaceCompiler.Compile(pendingEntry.Validated, mask, MapSurfaceCompiler.MaxFacesPerPatch) : compile(pendingEntry.Validated, mask); }
            catch (MapDocumentException error) when (MapCommonRefinement.NotRepresentable(error)) { throw new MapExactOverflowException(); }
            MapCompiledPatch local = compiled;
            compiled = MapEffectiveGeometry.TransformPatch(view, compiled);
            if (work is not null) { work.Compiles++; work.CompiledFaces += compiled.Faces.Count; }
            MapPrismValidationWorkspace.ReserveContext(checked(384L * compiled.Faces.Count));
            var cells = compiled.Faces.GroupBy(f => f.Key.Primitive).ToDictionary(g => g.Key,
                g => (IReadOnlyList<MapBoundFace>)Array.AsReadOnly(g.OrderBy(f => f.Key)
                    .Select(f => new MapBoundFace(f.Key, compiled.ExactTriangle(f))).ToArray()));
            entries.Add(key, new(mask, local, compiled, new ReadOnlyDictionary<int, IReadOnlyList<MapBoundFace>>(cells),
                new ReadOnlyDictionary<MapFaceKey, MapCompiledFace>(compiled.Faces.ToDictionary(f => f.Key))));
        }
        foreach (var (reference, requested) in pendingOpenings.OrderBy(p => p.Key.Anchor).ThenBy(p => p.Key.Id, StringComparer.Ordinal))
        {
            Pending entry = pending[requested.Record.Patch];
            MapOpeningPlane plane;
            chargeOpeningFaces?.Invoke(requested.Cells.Sum(slot => OpeningFaceCount(entry.Patch, slot)));
            try
            {
                plane = MapOpeningBoundary.Compile(entry.Validated,
                    requested.Record with { SlotCells = Array.AsReadOnly(requested.Cells.ToArray()) });
            }
            catch (MapDocumentException error) when (MapCommonRefinement.NotRepresentable(error)) { throw new MapExactOverflowException(); }
            IReadOnlyList<MapBoundFace> faces = Array.AsReadOnly(plane.Keys.Select((face, i) => new MapBoundFace(face, Transform(plane.ExactTriangles[i], requested.Record.Patch.SurfaceId))).ToArray());
            var cells = faces.GroupBy(f => f.Key.Primitive).ToDictionary(g => g.Key,
                g => (IReadOnlyList<MapBoundFace>)Array.AsReadOnly(g.OrderBy(f => f.Key).ToArray()));
            openings.Add(reference, new(requested.Record.Patch, MapSlotCellMask.Of(requested.Cells),
                new ReadOnlyDictionary<int, IReadOnlyList<MapBoundFace>>(cells)));
            if (work is not null) work.CompiledFaces += faces.Count;
        }
        MapExactTriangle Transform(MapExactTriangle triangle, string id) => new(MapEffectiveGeometry.Point(view, id, triangle.A),
            MapEffectiveGeometry.Point(view, id, triangle.B), MapEffectiveGeometry.Point(view, id, triangle.C));
        return new(view, entries, openings, validated, work, preparation.WaterMeter);
    }

    internal void RequireView(MapScopedSurfaces view)
    {
        if (!ReferenceEquals(view, View)) throw new ArgumentException("context view does not match", nameof(view));
    }

    internal IEnumerable<int> PhysicalCells(MapPatchKey patch) =>
        _entries.TryGetValue(patch, out var entry) ? entry.Cells.Keys : [];

    internal IReadOnlyList<MapBoundFace> Faces(MapCellDemand cell)
    {
        if (!_entries.TryGetValue(cell.Patch, out Entry? entry) || !entry.Mask.Contains(cell.SlotCell))
            throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand was not prepared")
            { Patch = cell.Patch, SlotCell = cell.SlotCell, Operation = nameof(Faces) };
        return entry.Cells.TryGetValue(cell.SlotCell, out IReadOnlyList<MapBoundFace>? faces) ? faces : Array.Empty<MapBoundFace>();
    }
    internal MapCompiledPatch LocalCompiled(MapPatchKey key) => _entries.TryGetValue(key, out Entry? entry) ? entry.LocalCompiled
        : throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand patch was not prepared")
        { Patch = key, Operation = nameof(LocalCompiled) };
    internal MapSlotCellMask Mask(MapPatchKey key) => _entries.TryGetValue(key, out Entry? entry) ? entry.Mask
        : throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand patch was not prepared")
        { Patch = key, Operation = nameof(Mask) };
    internal MapCompiledPatch Compiled(MapPatchKey key) => _entries.TryGetValue(key, out Entry? entry)
        ? entry.Compiled : throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand patch was not prepared")
        { Patch = key, Operation = nameof(Compiled) };
    /// <summary>A compiled face of a prepared patch by key, from an index built once per patch.</summary>
    internal MapCompiledFace CompiledFace(MapFaceKey key) => key.Patch is { } patch && _entries.TryGetValue(patch, out Entry? entry) &&
        entry.ByKey.TryGetValue(key, out MapCompiledFace face) ? face :
        throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand face was not prepared")
        { Patch = key.Patch, Face = key, Operation = nameof(CompiledFace) };
    internal MapValidatedSurfacePatch ValidatedPatch(MapPatchKey key) => _validated.TryGetValue(key, out MapValidatedSurfacePatch? validated)
        ? validated : throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand patch was not prepared")
        { Patch = key, Operation = nameof(ValidatedPatch) };
    internal IReadOnlyList<MapBoundFace> Opening(MapRecordRef reference, MapCellDemand cell)
    {
        if (!_openings.TryGetValue(reference, out OpeningEntry? entry) || entry.Patch != cell.Patch || !entry.Mask.Contains(cell.SlotCell))
            throw new MapBoundContextException(MapDocumentRefusal.ContextDemandUnprepared, "context demand opening cell was not prepared")
            { Patch = cell.Patch, SlotCell = cell.SlotCell, RecordId = reference.Id, Operation = nameof(Opening) };
        return entry.Cells.TryGetValue(cell.SlotCell, out IReadOnlyList<MapBoundFace>? faces) ? faces : Array.Empty<MapBoundFace>();
    }

    internal static int OpeningFaceCount(MapSurfacePatch patch, int slot)
    {
        int x = slot % 64 - patch.CellMinX, z = slot / 64 - patch.CellMinZ;
        if (slot is < 0 or >= 4096 || x < 0 || x >= patch.Width || z < 0 || z >= patch.Depth || patch.IsPresent(x, z))
            throw new MapDocumentException(slot is < 0 or >= 4096 ? MapDocumentRefusal.ValueOutsideRange :
                x < 0 || x >= patch.Width || z < 0 || z >= patch.Depth ? MapDocumentRefusal.SurfaceAddressOutOfPatch :
                MapDocumentRefusal.SpaceOpeningCellsInvalid, "opening must name absent cells in its patch")
            {
                Patch = patch.Key,
                SlotCell = slot,
                CellX = x,
                CellZ = z,
                ActualInteger = slot,
                MinimumInteger = slot is < 0 or >= 4096 ? 0 : null,
                MaximumInteger = slot is < 0 or >= 4096 ? 4095 : null
            };
        Span<MapLatticeTriangle> triangles = stackalloc MapLatticeTriangle[4];
        return MapSurfaceCompiler.Describe(patch, x, z, triangles);
    }
}
