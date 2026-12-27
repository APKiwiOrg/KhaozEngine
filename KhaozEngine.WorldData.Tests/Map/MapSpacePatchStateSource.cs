using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed class MapSpacePatchStateSource(MapScopedSurfaces original, MapPatchStatus ceiling) : IMapSurfaceAcquisitionSource
{
    private readonly MapPatchRead[] _reads = original.FactsForTests.Reads.ToArray();

    public string SnapshotId => "fixture-ceiling-" + ceiling;
    public string RootSha256 { get; } = new('a', 64);
    public IReadOnlyList<MapSurfaceRef> Surfaces => original.Surfaces;

    public MapPatchRead ReadPatch(MapPatchKey key)
    {
        var read = _reads.FirstOrDefault(candidate => candidate.Key == key);
        if (read is null) return new(key, MapPatchStatus.KnownEmpty, null, null, null, 0);
        return key.SurfaceId == "ceiling" && ceiling != MapPatchStatus.Present ? new(key, ceiling, null, null, null, 0) : read;
    }

    public MapPatchFindResult FindPatches(MapSurfaceScope scope)
    {
        var reads = _reads.Select(p => ReadPatch(p.Key)).ToArray();
        var unavailable = reads.Where(p => p.Status is MapPatchStatus.Unloaded or MapPatchStatus.Missing).ToArray();
        var empty = reads.Where(p => p.Status == MapPatchStatus.KnownEmpty)
            .Select(p => new MapCoveredRange(p.Key.SurfaceId, new(p.Key.SlotX, p.Key.SlotZ, p.Key.SlotX + 1, p.Key.SlotZ + 1))).ToArray();
        return new(unavailable.Length == 0 ? MapFindStatus.Complete : MapFindStatus.Incomplete,
            scope, SnapshotId, reads.Where(p => p.Status == MapPatchStatus.Present).ToArray(), empty, unavailable, 0);
    }

    public IMapSurfaceAcquisitionSession OpenAcquisition(MapSurfaceScope scope) => new Session(this, scope);

    private sealed class Session(MapSpacePatchStateSource source, MapSurfaceScope scope) : IMapSurfaceAcquisitionSession
    {
        private readonly SortedSet<MapPatchKey> _reserved = new(source._reads.Select(p => p.Key));
        public string SnapshotId => source.SnapshotId;
        public string RootSha256 => source.RootSha256;
        public int PagesRead => 0;
        public IReadOnlyList<MapPatchKey> ReservedPatchKeys => _reserved.ToArray();

        public bool TryGetSurface(string surfaceId, out MapSurfaceRef? surface)
        {
            surface = source.Surfaces.FirstOrDefault(s => s.Id == surfaceId);
            return surface is not null;
        }

        public MapPatchFindResult FindPatches() => source.FindPatches(scope);
        public MapPatchRead ReadPatch(MapPatchKey key)
        {
            _reserved.Add(key);
            return source.ReadPatch(key);
        }

        public bool TryGetIncidentRecords(MapPatchKey acquiredKey, out IReadOnlyList<MapRecordRef>? records)
        {
            records = [];
            return true;
        }

        public void Dispose() { }
    }
}
