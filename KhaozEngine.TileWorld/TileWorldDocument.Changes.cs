using System;

namespace KhaozEngine.TileWorld;

/// <summary>The parts of a world beside its regions.</summary>
internal enum TileWorldPart
{
    /// <summary>Id, name, tile size, planes, their height, the next object id and the catalog paths.</summary>
    Header,
    Foliage,
    Clearance,
    /// <summary>The markers that the source knows from its manifest.</summary>
    Index,
}

public sealed partial class TileWorldDocument
{
    private readonly ulong[] _partChangedAt = new ulong[4];

    /// <summary>The time of this world, which goes up at each change that counts.</summary>
    internal ulong Now { get; private set; }

    internal TileNativeWorld? Native { get; set; }
    internal TileSaveState SaveState { get; set; } = TileSaveState.Empty;
    internal TileSavedContent? SavedContent { get; set; }
    internal bool TracksSavedContent { get; private set; }
    internal ulong AuthoredAt { get; private set; }
    internal ulong RegionMembershipVersion { get; private set; }

    internal void RegionMembershipChanged() => RegionMembershipVersion++;

    internal void TrackSavedContent()
    {
        if (TracksSavedContent) return;
        if (SaveState.Home is null || AuthoredAt <= SaveState.SavedAt) SavedContent = new(this);
        TracksSavedContent = true;
    }

    /// <summary>Counts a change and gives its time.</summary>
    internal ulong Tick() => ++Now;

    internal ulong TickAuthored() => AuthoredAt = Tick();

    /// <summary>A part has changed.</summary>
    internal void Touch(TileWorldPart part, bool authored = true)
    {
        if (_puttingBackStep) return;
        _partChangedAt[(int)part] = authored && part != TileWorldPart.Index ? TickAuthored() : Tick();
    }

    /// <summary>The time of the last change of a part.</summary>
    internal ulong ChangedAt(TileWorldPart part) => _partChangedAt[(int)part];

    /// <summary>Collects and marks the changed regions and parts for one native version.</summary>
    internal TileHandover Collect(TileVersion? from, TileVersion? shown, TileRowWriter writer)
    {
        ulong at = Now;
        ulong since = from?.At ?? 0;
        ulong editedSince = shown?.At ?? 0;
        int parts = 0;
        for (int i = 0; i < _partChangedAt.Length; i++)
            if (from is null || _partChangedAt[i] > since) parts |= 1 << i;

        int count = 0;
        int layerCount = 0;
        foreach (TileRegion region in LoadedRegions)
        {
            if (from is not null && region.ChangedAt <= since) continue;
            count++;
            layerCount = checked(layerCount + region.Planes.Length * TilePlaneData.LayerCount);
        }

        TileHandedRegion[] loaded = [];
        TileNativeBlock?[] layers = [];
        if (count != 0)
        {
            loaded = new TileHandedRegion[count];
            layers = new TileNativeBlock?[layerCount];
        }
        var departed = UnloadedRegionHashes.Since(from?.At);
        TileHandover.ThrowIfRefusedForTests();
        var handover = new TileHandover { Base = from, At = at, Loaded = loaded, Departed = departed, Parts = parts };

        if (count == 0) return handover;
        int index = 0;
        int offset = 0;
        foreach (TileRegion region in LoadedRegions)
        {
            if (from is not null && region.ChangedAt <= since) continue;
            var objects = region.ObjectRows.Lend(writer);
            var markers = region.MarkerRows.Lend(writer);
            int length = region.Planes.Length * TilePlaneData.LayerCount;
            ReadOnlyMemory<TileNativeBlock?> regionLayers = layers.AsMemory(offset, length);
            foreach (TilePlaneData plane in region.Planes)
            {
                plane.MarkLayers(layers.AsSpan(offset, TilePlaneData.LayerCount));
                offset += TilePlaneData.LayerCount;
            }
            loaded[index++] = new(region, region.JoinedAt > since, UnloadedRegionHashes.EditedSince(region.Coord, editedSince))
            {
                Objects = objects,
                Markers = markers,
                Layers = regionLayers,
            };
        }
        return handover;
    }

    /// <summary>Drops old departures and remembered edits without dropping any known hash.</summary>
    internal void Forget(ulong upTo) => UnloadedRegionHashes.Forget(upTo);
}
