using System;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldDocument
{
    private bool _puttingBackStep;
    internal TileWorldMemory? EditMemory { get; private set; }

    internal TileWorldStep? Step { get; private set; }
    internal ulong DirtyWrites { get; private set; }
    internal ulong StepMarkVersion { get; private set; }

    internal void SetStep(TileWorldStep? step) => Step = step;

    internal int BeginObjectIndexNotes() => _objectIndex.BeginNotes();
    internal void EndObjectIndexNotes() => _objectIndex.EndNotes();

    internal void BeginRegionChangeNotes()
    {
        _regions.Begin();
        _regionChanges.Begin();
        EditMemory!.Begin();
        UnloadedRegionHashes.Begin();
    }

    internal void EndRegionChangeNotes()
    {
        UnloadedRegionHashes.End();
        _regionChanges.End();
        EditMemory!.End();
        _regions.End();
    }

    internal void NoteDirtyWrite() => DirtyWrites++;

    internal void NoteJoining(TileRegion region, TileArrival arrival) => Step?.NoteJoining(region, arrival);

    internal void NoteLeaving(object thing)
    {
        if (Step is not { } step) return;
        TileRegion? region = TileRollbackItems.RegionOf(thing);
        if (region is null) return;
        region.BeforeWrite();
        step.NoteLeaving(region, thing);
    }

    internal void ThrowIfStepRuns()
    {
        if (Step is not null)
            throw new TileWorldException(TileWorldRefusal.StepRunning, "This operation cannot run inside a tile world edit.");
    }

    internal TileWorldStart MarkForStep()
    {
        var memory = EditMemory ?? TileWorldMemory.Begin(LoadedRegions);
        var mark = new TileWorldStart(
            Now, AuthoredAt, DirtyWrites, RegionMembershipVersion, NextObjectId,
            _regionChanges.Mark, _regions.Capture(), UnloadedRegionHashes.Capture(), Source?.CaptureIndex(),
            (ulong[])_partChangedAt.Clone(), new(Id, DisplayName, TileSize, PlaneCount, PlaneHeight, CatalogPaths.ToArray()),
            _foliageLayers.ToArray(), Clearance, memory.Capture(), _unindexedObjects);
        EditMemory = memory;
        StepMarkVersion++;
        return mark;
    }

    internal void PutBack(TileWorldStart start, int indexPlace)
    {
        Native?.AbandonAfter(start.At);
        _objectIndex.GoBack(indexPlace);
        _regions.PutBack(start.Table);
        _regionChanges.PutBack(start.RegionChanges);
        UnloadedRegionHashes.PutBack(start.Known);
        if (start.Source is { } index) Source!.PutBackIndex(index);
        EditMemory!.PutBack(start.Memory);
        _unindexedObjects = start.UnindexedObjects;

        _puttingBackStep = true;
        (Id, DisplayName, TileSize, PlaneCount, PlaneHeight) =
            (start.Header.Id, start.Header.DisplayName, start.Header.TileSize, start.Header.PlaneCount, start.Header.PlaneHeight);
        CatalogPaths.PutBack(start.Header.CatalogPaths);
        _foliageLayers.Clear();
        _foliageLayers.AddRange(start.Foliage);
        Clearance = start.Clearance;
        _puttingBackStep = false;

        start.Parts.CopyTo(_partChangedAt, 0);
        AuthoredAt = start.AuthoredAt;
        RegionMembershipVersion = start.RegionMembership;
        DirtyWrites = start.DirtyWrites;
        ulong at = Tick();
        if (NextObjectId != start.NextObjectId) _partChangedAt[(int)TileWorldPart.Header] = at;
    }
}

internal sealed record TileWorldStart(
    ulong At, ulong AuthoredAt, ulong DirtyWrites, ulong RegionMembership, long NextObjectId,
    int RegionChanges, int Table, TileKnownMark Known, TileSourceIndex? Source,
    ulong[] Parts, TileHeaderValues Header, TileFoliageLayer[] Foliage, TileClearanceSettings? Clearance, TileWorldMemory.Mark Memory,
    bool UnindexedObjects);
