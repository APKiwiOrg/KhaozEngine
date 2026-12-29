using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipQueryRecords(MapScopedSurfaces view, MapTopologyRecord[] records)
{
    readonly Dictionary<MapRecordRef, MapSpaceDoc> _spaces = [];
    readonly Dictionary<MapSpaceDoc, string> _owners = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<(string Owner, string Role), MapOccupiedBoundary> _boundaries = [];
    Dictionary<string, MapTopologyRecord>? _byId;

    internal MapSpaceDoc Space(MapRecordRef reference)
    {
        if (_spaces.TryGetValue(reference, out var space)) return space;
        space = MapSpaceGeometry.Record<MapSpaceDoc>(view, reference);
        _spaces.Add(reference, space);
        return space;
    }

    internal string Owner(MapSpaceDoc space)
    {
        if (space.AliasOf is null) return space.Id;
        if (_owners.TryGetValue(space, out string? owner)) return owner;
        owner = MapSpaceGeometry.Owner(view, space);
        _owners.Add(space, owner);
        return owner;
    }

    internal MapSpaceDoc Child(string owner) =>
        Record(owner) as MapSpaceDoc ?? MapPreparedPointMembership.FindChild(view, owner);

    internal MapOccupiedBoundary Boundary(string owner, string role)
    {
        var key = (owner, role);
        if (_boundaries.TryGetValue(key, out var boundary)) return boundary;
        boundary = MapOccupiedPartitions.Boundary(view, owner, role, Record(owner));
        _boundaries.Add(key, boundary);
        return boundary;
    }

    MapTopologyRecord? Record(string id)
    {
        if (_byId is null)
        {
            _byId = new(records.Length, StringComparer.Ordinal);
            foreach (var record in records) _byId.TryAdd(record.Id, record);
        }
        return _byId.GetValueOrDefault(id);
    }
}
