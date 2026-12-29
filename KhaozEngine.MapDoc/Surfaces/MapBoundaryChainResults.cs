using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Resolutions and coverage verdicts shared by the consumers of an acquired chain.</summary>
internal sealed class MapBoundaryChainResults
{
    sealed class Entry
    {
        internal int Uses;
        internal MapChainResolution? Resolution;
        internal bool CoverageChecked;
        internal ExceptionDispatchInfo? CoverageError;
    }

    readonly Dictionary<MapRecordRef, Entry> _entries = new();

    internal long RetainedPoints { get; private set; }

    Entry FindOrAdd(MapRecordRef reference)
    {
        if (!_entries.TryGetValue(reference, out var result))
            _entries.Add(reference, result = new());
        return result;
    }

    internal void Plan(MapRecordRef reference) => FindOrAdd(reference).Uses++;

    internal void Finish(MapRecordRef reference)
    {
        if (_entries.TryGetValue(reference, out var entry) && entry.Uses > 0 && --entry.Uses == 0)
        {
            RetainedPoints -= entry.Resolution?.Points.Count ?? 0;
            _entries.Remove(reference);
        }
    }

    internal MapChainResolution Resolve(MapRecordRef reference, MapBoundaryChain chain, MapScopedSurfaces view,
        MapBoundarySources sources)
    {
        var entry = FindOrAdd(reference);
        if (entry.Resolution is { } kept) return kept;
        var resolved = MapBoundaryGeometry.ResolveChain(chain, view, preparedSource: null, sources: sources);
        entry.Resolution = resolved;
        RetainedPoints += resolved.Points.Count;
        return resolved;
    }

    internal void CheckCoverage(MapRecordRef reference, Action check)
    {
        var entry = FindOrAdd(reference);
        if (!entry.CoverageChecked)
        {
            try { check(); }
            catch (Exception error) when (error is MapDocumentException or MapExactOverflowException or OverflowException)
            {
                entry.CoverageError = ExceptionDispatchInfo.Capture(error);
            }
            entry.CoverageChecked = true;
        }
        entry.CoverageError?.Throw();
    }
}
