using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Invariant inputs to the ordered point kernel, with room operations evaluated at their original call sites.</summary>
internal sealed class MapPreparedPointMembership
{
    readonly MapScopedSurfaces _view;
    readonly MapPreparedFoliageMembership? _store;
    Prism?[]? _rooms;
    ConcurrentDictionary<(string Owner, string Role), MapOccupiedBoundary>? _boundaries;

    internal MapPreparedPointMembership(MapScopedSurfaces view, MapTopologyRecord[] records, MapPreparedFoliageMembership? store = null)
    {
        _view = view;
        _store = store;
        Records = new(records);
        _rooms = new Prism?[Records.Prisms.Length];
    }

    internal MapMembershipPointRecords Records { get; }
    internal bool IsFor(MapScopedSurfaces view) => ReferenceEquals(_view, view);
    internal bool IsAttached => Volatile.Read(ref _rooms) is not null;
    internal (int Slots, int Initialized) RoomStateForTests => Volatile.Read(ref _rooms) is { } rooms
        ? (rooms.Length, rooms.Count(room => room is not null)) : default;

    internal void Detach() => Volatile.Write(ref _rooms, null);

    internal string Owner(int index) => Room(index)?.Owner.Value ?? SpaceOwner(_view, Records.Prisms[index].Space);
    internal string Parent(int index) => Room(index)?.Parent.Value ?? SpaceOwner(_view, Records.Prisms[index].Parent);
    internal void Validate(int index) => _ = Room(index)?.Validated.Value ?? MapMembershipColdInput.RequirePrism(_view, Records.Prisms[index]);
    internal MapSpaceDoc Child(int index, string owner) => Room(index)?.Child.Value ?? FindChild(_view, owner);
    internal (MapExactValue Lower, MapExactValue Upper) Heights(int index) =>
        Room(index)?.Heights.Value ?? MapPrismGeometry.Heights(_view, Records.Prisms[index]);

    internal bool Contains(int index, MapExactXz point)
    {
        var prism = Records.Prisms[index];
        MapPrismGeometry.CheckPointBudget(_view, prism);
        var polygon = _store is { } store && IsAttached
            ? store.Polygon(_view, prism)
            : Room(index)?.Polygon.Value ?? MapPrismGeometry.CompilePolygon(_view, prism);
        return polygon.Contains(point);
    }

    internal MapOccupiedBoundary Boundary(string owner, string role)
    {
        if (!IsAttached) return MapOccupiedPartitions.Boundary(_view, owner, role);
        return _store?.Boundary(_view, owner, role) ?? LazyInitializer.EnsureInitialized(ref _boundaries).GetOrAdd((owner, role),
            static (key, view) => MapOccupiedPartitions.Boundary(view, key.Owner, key.Role), _view);
    }

    Prism? Room(int index) => Volatile.Read(ref _rooms) is { } rooms
        ? Volatile.Read(ref rooms[index]) ?? CreateRoom(rooms, index) : null;

    Prism CreateRoom(Prism?[] rooms, int index)
    {
        var room = new Prism(_view, Records.Prisms[index]);
        return Interlocked.CompareExchange(ref rooms[index], room, null) ?? room;
    }

    sealed class Prism(MapScopedSurfaces view, MapPrismDomain prism)
    {
        internal readonly Lazy<string> Owner = new(() => SpaceOwner(view, prism.Space));
        internal readonly Lazy<string> Parent = new(() => SpaceOwner(view, prism.Parent));
        internal readonly Lazy<MapSpaceDoc> Validated = new(() => MapMembershipColdInput.RequirePrism(view, prism));
        internal readonly Lazy<MapWaterDomain> Polygon = new(() => MapPrismGeometry.CompilePolygon(view, prism));
        internal readonly Lazy<(MapExactValue Lower, MapExactValue Upper)> Heights = new(() => MapPrismGeometry.Heights(view, prism));
        internal readonly Lazy<MapSpaceDoc> Child = new(() => FindChild(view, SpaceOwner(view, prism.Space)));
    }

    static string SpaceOwner(MapScopedSurfaces view, MapRecordRef space) =>
        MapSpaceGeometry.Owner(view, MapSpaceGeometry.Record<MapSpaceDoc>(view, space));

    internal static MapSpaceDoc FindChild(MapScopedSurfaces view, string owner) =>
        MapSpaceGeometry.Records(view).OfType<MapSpaceDoc>().First(space => space.Id == owner);
}

internal readonly struct MapMembershipPointRecords
{
    internal MapMembershipPointRecords(MapTopologyRecord[] records, long? prismVertices = null)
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
        else
        {
            var counts = prisms.CountBy(p => p.Space.Id, StringComparer.Ordinal).ToDictionary();
            if (rooms.Any(room => room.AliasOf is null && (!counts.TryGetValue(room.Id, out int count) || count != 1)))
                Refusal = "room requires one acquired prism";
            else
                PrismVertices = prismVertices ?? Prisms.Sum(MapPrismGeometry.Cost);
        }
    }

    internal MapPrismDomain[] Prisms { get; }
    internal MapSpaceFootprint[] Footprints { get; }
    internal MapCavePortal[] Portals { get; }
    internal MapSpaceDoc[] Spaces { get; }
    internal long PrismVertices { get; }
    internal string? Refusal { get; }
}
