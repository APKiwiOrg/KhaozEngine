using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>A room and its ring are stored in one patch, so a patch tells alone whether it holds both.</summary>
internal static class MapRoomRings
{
    /// <summary>The rings of a patch whose room is stored elsewhere, then its rooms that have no ring there.</summary>
    internal static IEnumerable<MapDocumentFinding> Parted(MapPatchKey patch, IEnumerable<MapTopologyRecord> records)
    {
        HashSet<string>? ringed = null;
        List<MapSpaceDoc>? rooms = null;
        foreach (MapTopologyRecord record in records)
            if (record is MapSpaceDoc { Kind: MapSpaceKind.Room, AliasOf: null } room) (rooms ??= []).Add(room);
            else if (record is MapPrismDomain { Space: { } space } ring)
            {
                (ringed ??= new(StringComparer.Ordinal)).Add(space.Id);
                if (space.Anchor != patch)
                    yield return new(MapDocumentRefusal.SpacePrismPatchMismatch, $"prism '{ring.Id}' is not stored with its room '{space.Id}'")
                    { RecordId = ring.Id, SpaceId = space.Id, Patch = patch, ExpectedPatch = space.Anchor, FieldPath = "Space.Anchor" };
            }
        foreach (MapSpaceDoc room in rooms ?? [])
            if (ringed?.Contains(room.Id) != true)
                yield return new(MapDocumentRefusal.SpacePrismPatchMismatch, $"room '{room.Id}' has no prism in its patch")
                { SpaceId = room.Id, Patch = patch, ActualCount = 0, ExpectedCount = 1 };
    }

    internal static void Require(MapPatchKey patch, IEnumerable<MapTopologyRecord> records)
    {
        if (Parted(patch, records).FirstOrDefault() is { } parted) throw MapDocumentRefusalFactory.FromFinding(parted, parted.Message);
    }
}
