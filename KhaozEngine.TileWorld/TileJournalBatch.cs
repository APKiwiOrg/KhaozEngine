using System.Collections.Immutable;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileJournalPair(RegionCoord Key, ulong Serial);

internal readonly record struct TilePatchAction(RegionCoord Key, TileBlockAction Resident, TileBlockAction Source,
    khaoz_worldstore_change_cause Cause)
{
    internal static TilePatchAction Compare(TileRegionImage region) => new(region.Coord,
        region.Present ? TileBlockAction.Replace : TileBlockAction.Keep, TileBlockAction.Keep,
        khaoz_worldstore_change_cause.KHAOZ_WORLDSTORE_EDIT);

    internal static TilePatchAction Compare(RegionCoord source) => new(source, TileBlockAction.Keep,
        TileBlockAction.Keep, khaoz_worldstore_change_cause.KHAOZ_WORLDSTORE_EDIT);
}

internal readonly record struct TileJournalEntry(RegionCoord Key, ulong Serial, TileBlockAction Resident,
    TileBlockAction Source = TileBlockAction.Keep, khaoz_worldstore_change_cause Cause = khaoz_worldstore_change_cause.KHAOZ_WORLDSTORE_EDIT)
{
    internal TilePatchAction Action => new(Key, Resident, Source, Cause);
}

internal readonly record struct TileJournalBatch(ImmutableArray<TileJournalEntry> Entries, TileCommit Previous = default)
{
    internal ImmutableArray<TilePatchAction> Projections { get; init; }
    internal bool HasOmissions { get; init; }
    internal khaoz_worldstore_change_cause? OrderCause { get; init; }
}

internal readonly record struct TileCommit(khaoz_tiles_publication_info Info, ImmutableArray<TileJournalPair> Included,
    TileCatalogImage? Selection)
{
    internal khaoz_tiles_read_context Context => TileNativeWriter.ContextOf(Info);
}
