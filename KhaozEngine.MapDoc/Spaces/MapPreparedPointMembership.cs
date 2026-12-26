using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Invariant inputs to the ordered point kernel, with room operations evaluated at their original call sites.</summary>
internal sealed class MapPreparedPointMembership
{
    readonly MapScopedSurfaces _view;
    readonly Prism?[] _rooms;
    ConcurrentDictionary<(string Owner, string Role), MapOccupiedBoundary>? _boundaries;

    internal MapPreparedPointMembership(MapScopedSurfaces view, MapTopologyRecord[] records)
    {
        _view = view;
        Records = new(records);
        _rooms = new Prism?[Records.Prisms.Length];
    }

    internal MapMembershipPointRecords Records { get; }
    internal string Owner(int index) => Room(index).Owner.Value;
    internal string Parent(int index) => Room(index).Parent.Value;
    internal void Validate(int index) => _ = Room(index).Validated.Value;
    internal MapSpaceDoc Child(int index) => Room(index).Child.Value;
    internal (MapExactValue Lower, MapExactValue Upper) Heights(int index) => Room(index).Heights.Value;

    internal bool Contains(int index, MapExactXz point)
    {
        MapPrismGeometry.CheckPointBudget(_view, Records.Prisms[index]);
        return Room(index).Polygon.Value.Contains(point);
    }

    internal MapOccupiedBoundary Boundary(string owner, string role) => MapSceneAdmission.Current is not null
        ? MapOccupiedPartitions.Boundary(_view, owner, role)
        : LazyInitializer.EnsureInitialized(ref _boundaries).GetOrAdd((owner, role),
            static (key, view) => MapOccupiedPartitions.Boundary(view, key.Owner, key.Role), _view);

    Prism Room(int index) => Volatile.Read(ref _rooms[index]) ?? CreateRoom(index);

    Prism CreateRoom(int index)
    {
        var room = new Prism(_view, Records.Prisms[index]);
        return Interlocked.CompareExchange(ref _rooms[index], room, null) ?? room;
    }

    sealed class Prism(MapScopedSurfaces view, MapPrismDomain prism)
    {
        internal readonly Lazy<string> Owner = new(() => SpaceOwner(view, prism.Space));
        internal readonly Lazy<string> Parent = new(() => SpaceOwner(view, prism.Parent));
        internal readonly Lazy<MapSpaceDoc> Validated = new(() => MapMembershipColdInput.RequirePrism(view, prism));
        internal readonly Lazy<MapWaterDomain> Polygon = new(() => MapPrismGeometry.CompilePolygon(view, prism));
        internal readonly Lazy<(MapExactValue Lower, MapExactValue Upper)> Heights = new(() => MapPrismGeometry.Heights(view, prism));
        internal readonly Lazy<MapSpaceDoc> Child = new(() => FindChild(view, SpaceOwner(view, prism.Space)));

        static string SpaceOwner(MapScopedSurfaces view, MapRecordRef space) =>
            MapSpaceGeometry.Owner(view, MapSpaceGeometry.Record<MapSpaceDoc>(view, space));
    }

    internal static MapSpaceDoc FindChild(MapScopedSurfaces view, string owner) =>
        MapSpaceGeometry.Records(view).OfType<MapSpaceDoc>().First(space => space.Id == owner);
}

internal readonly struct MapMembershipPointRecords
{
    internal MapMembershipPointRecords(MapTopologyRecord[] records)
    {
        var prisms = records.OfType<MapPrismDomain>().ToArray();
        Prisms = prisms;
        Footprints = records.OfType<MapSpaceFootprint>().ToArray();
        Portals = records.OfType<MapCavePortal>().ToArray();
        Spaces = records.OfType<MapSpaceDoc>().ToArray();
        var rooms = Spaces.Where(s => s.Kind == MapSpaceKind.Room).ToArray();
        var roomIds = rooms.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        if (Footprints.Any(f => roomIds.Contains(f.Space.Id)))
            Refusal = "room occupancy requires its prism, not a second lattice domain";
        else if (rooms.Any(room => room.AliasOf is null && prisms.Count(p => p.Space.Id == room.Id) != 1))
            Refusal = "room requires one acquired prism";
        else
            PrismVertices = Prisms.Sum(MapPrismGeometry.Cost);
    }

    internal MapPrismDomain[] Prisms { get; }
    internal MapSpaceFootprint[] Footprints { get; }
    internal MapCavePortal[] Portals { get; }
    internal MapSpaceDoc[] Spaces { get; }
    internal long PrismVertices { get; }
    internal string? Refusal { get; }
}

internal sealed class MapMembershipPreparationWork
{
    internal bool EveryPrismForTests { get; init; }
}
