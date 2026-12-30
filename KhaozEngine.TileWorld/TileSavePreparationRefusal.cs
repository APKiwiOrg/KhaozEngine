using System;
using static KhaozEngine.Native.Interop.khaoz_tiles_write_reason;

namespace KhaozEngine.TileWorld;

internal static class TileSavePreparationRefusal
{
    internal static TileWorldException Describe(TileWorldDocument doc, string directory, Exception error)
    {
        if (error is TileWorldException { Reason: not null } existing)
            return existing.WithSaveResult(existing.Message, directory, TileWorldSaveOutcome.Refused);

        var (reason, field, region) = error is TileWriteRefusedException write
            ? WriterReason(write)
            : HandoverReason(doc);
        string source = reason == TileWorldRefusal.RegionJsonMalformed && region is { } key
            ? TileWorldFile.RegionPath(directory, key) : TileWorldFile.ManifestPath(directory);
        return new TileWorldException(reason,
            $"{TileRefusalDetails.Location(source)}: cannot prepare the world save. {TileRefusalDetails.Reason(error)}", error)
        {
            SourceName = source, Region = region, Field = field,
            TileSize = reason == TileWorldRefusal.ManifestTileSizeInvalid ? doc.TileSize : null,
            PlaneCount = reason == TileWorldRefusal.ManifestPlaneCountInvalid ? doc.PlaneCount : null,
            WorldDirectory = directory, SaveOutcome = TileWorldSaveOutcome.Refused,
        };
    }

    private static (TileWorldRefusal Reason, string? Field, RegionCoord? Region) WriterReason(TileWriteRefusedException error) =>
        error.Reason switch
        {
            (uint)KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE when error.Field == "tileSize" =>
                (TileWorldRefusal.ManifestTileSizeInvalid, error.Field, error.Region),
            (uint)KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE or (uint)KHAOZ_TILES_WRITE_SLOT_EMPTY =>
                (TileWorldRefusal.ManifestJsonMalformed, error.Field, error.Region),
            (uint)KHAOZ_TILES_WRITE_MARKER_NAME_MISSING =>
                (TileWorldRefusal.ManifestJsonMalformed, "markers.name", error.Region),
            (uint)KHAOZ_TILES_WRITE_REGION_HASH_MISSING =>
                (TileWorldRefusal.ManifestRegionHashMissing, error.Field, error.Region),
            (uint)KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE =>
                (TileWorldRefusal.RegionJsonMalformed, error.Field, error.Region),
            _ => (TileWorldRefusal.WorldSaveIoFailed, error.Field, error.Region),
        };

    private static (TileWorldRefusal Reason, string? Field, RegionCoord? Region) HandoverReason(TileWorldDocument doc)
    {
        if (!float.IsFinite(doc.TileSize))
            return (TileWorldRefusal.ManifestTileSizeInvalid, "tileSize", null);
        if (!float.IsFinite(doc.PlaneHeight))
            return (TileWorldRefusal.ManifestJsonMalformed, "planeHeight", null);
        if (doc.PlaneCount < 1)
            return (TileWorldRefusal.ManifestPlaneCountInvalid, "planeCount", null);
        foreach (TileRegion region in doc.LoadedRegions)
            foreach (TileMarker marker in region.Markers)
                if (marker.Name is null)
                    return (TileWorldRefusal.ManifestJsonMalformed, "markers.name", region.Coord);
        return (TileWorldRefusal.WorldSaveIoFailed, null, null);
    }
}
