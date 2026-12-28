namespace KhaozEngine.MapDoc;

/// <summary>The largest map files that the engine reads and writes.</summary>
public static class MapDocumentLimits
{
    /// <summary>The bytes of a one-file map, and of the <c>map.json</c> of a tiled map.</summary>
    public const long MaxRootBytes = 128L * 1024 * 1024;

    /// <summary>The bytes of a one-file map or a <c>map.json</c> of an older format version, which a load converts first.</summary>
    public const long MaxConvertedRootBytes = 48L * 1024 * 1024;

    /// <summary>The objects and lists of a one-file map, or of a <c>map.json</c>, together.</summary>
    public const int MaxRootContainers = 4_194_304;

    /// <summary>The bytes of one tile file.</summary>
    public const long MaxTileBytes = 128L * 1024 * 1024;

    /// <summary>The placements, spawns, player spawns and sculpt tiles of one tile file together.</summary>
    public const int MaxTileRows = 1_048_576;
}
