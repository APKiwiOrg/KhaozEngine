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

    /// <summary>Counts a change and gives its time.</summary>
    internal ulong Tick() => ++Now;

    /// <summary>A part has changed.</summary>
    internal void Touch(TileWorldPart part) => _partChangedAt[(int)part] = Tick();

    /// <summary>The time of the last change of a part.</summary>
    internal ulong ChangedAt(TileWorldPart part) => _partChangedAt[(int)part];

    /// <summary>Drops old departures and remembered edits without dropping any known hash.</summary>
    internal void Forget(ulong upTo) => UnloadedRegionHashes.Forget(upTo);
}
