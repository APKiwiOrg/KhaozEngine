using System;
using System.Globalization;
using System.IO;

namespace KhaozEngine.TileWorld;

/// <summary>Loads and saves tile worlds through native worlddata.</summary>
public static partial class TileWorldFile
{
    /// <summary>Format version this engine writes, and the version every load is migrated up to.</summary>
    public const int CurrentFormatVersion = 1;
    /// <summary>Value of the manifest's <c>$schema</c> field.</summary>
    public const string SchemaUri = "https://khaozengine.dev/schemas/tileworld.world.schema.json";
    /// <summary>Name of the manifest file inside a world directory.</summary>
    public const string ManifestFileName = "world.json";
    /// <summary>Name of the subdirectory holding the region files.</summary>
    public const string RegionsDirectoryName = "regions";

    /// <summary>File name of one region, <c>r_&lt;rx&gt;_&lt;rz&gt;.json</c>. Invariant culture, because a
    /// negative coordinate under a culture with its own minus sign would write a name this engine could not
    /// read back.</summary>
    public static string RegionFileName(RegionCoord c) => string.Create(CultureInfo.InvariantCulture, $"r_{c.Rx}_{c.Rz}.json");
    /// <summary>Path of the manifest inside a world directory.</summary>
    public static string ManifestPath(string directory) => Path.Combine(directory, ManifestFileName);
    /// <summary>Path of one region file inside a world directory.</summary>
    public static string RegionPath(string directory, RegionCoord c) => Path.Combine(directory, RegionsDirectoryName, RegionFileName(c));

    /// <summary>True when the directory holds a world manifest.</summary>
    public static bool Exists(string directory) => File.Exists(ManifestPath(directory));

    /// <summary>Saves a complete revision and clears the dirty marks covered by a committed home save.</summary>
    public static void Save(TileWorldDocument doc, string directory, bool force = false)
        => Save(doc, directory, force, replace: false);

    /// <summary>Saves a tile world, with explicit replacement available for a fully loaded world.</summary>
    public static void Save(TileWorldDocument doc, string directory, bool force, bool replace)
    {
        ArgumentNullException.ThrowIfNull(doc);
        doc.ThrowIfStepRuns();
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        using var lease = TileSaveLock.AcquireForSave(directory, create: true);
        using var pending = TilePendingSave.Prepare(doc, lease, TileNativeVersionSave.Instance, force, replace);
        pending.ThrowIfFailed(pending.Commit());
    }

    /// <summary>Loads the manifest and every hash-checked region through native worlddata, with file refusals reported by <see cref="TileWorldException"/>.</summary>
    public static TileWorldDocument Load(string directory, TileWorldLoadOptions? options = null) =>
        LoadWithRegionReader(directory, options, TileRegionDiskReader.Load);

    internal static TileWorldDocument LoadWithRegionReader(string directory, TileWorldLoadOptions? options,
        TileRegionReader readRegion, string? absoluteDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        absoluteDirectory ??= Path.GetFullPath(directory);
        TileLoadedManifest manifest;
        using (var capture = TileManifestCapture.Read(directory, absoluteDirectory))
            manifest = capture.Open(options, trackSaveState: true);
        try { return LoadRegions(manifest); }
        catch (TileWorldException first) when (first.Reason is TileWorldRefusal.RegionReadFailed or TileWorldRefusal.RegionHashMismatch)
        {
            TileLoadedManifest next;
            using (var second = CaptureAgain(directory, absoluteDirectory))
            {
                if (second is null || second.ReadRevision() == manifest.Revision) throw;
                next = second.Open(options, trackSaveState: true);
            }
            return LoadRegions(next);
        }

        TileWorldDocument LoadRegions(TileLoadedManifest opened)
        {
            var source = TileWorldSource.FromRows(directory, opened.Rows, [], absoluteDirectory);
            foreach (RegionCoord coord in source.KnownRegions) source.EnsureLoaded(coord, readRegion);
            source.TrackOpenedManifest(opened);
            return source.Document;
        }
    }

    private static TileManifestCapture? CaptureAgain(string directory, string absoluteDirectory)
    {
        try { return TileManifestCapture.Read(directory, absoluteDirectory); }
        catch (TileWorldException) { return null; }
    }

    static readonly object WindowsAtomicPublication = new();

    internal static void WriteAtomic(string path, byte[] bytes, bool shortScratchName = false)
    {
        string tmp = shortScratchName
            ? Path.Combine(Path.GetDirectoryName(path)!, $".tilewrite-{Guid.NewGuid():N}.tmp")
            : $"{path}.{Guid.NewGuid():N}.tmp";
        bool ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(bytes);
            }
            // Windows can refuse simultaneous replacements of the same destination.
            if (OperatingSystem.IsWindows())
            {
                lock (WindowsAtomicPublication) File.Move(tmp, path, overwrite: true);
            }
            else File.Move(tmp, path, overwrite: true);
        }
        catch when (ownsTemporary)
        {
            try { File.Delete(tmp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}

internal delegate TileRegionFileRead TileRegionReader(string directory, string absoluteDirectory, RegionCoord coord, string? expectedHash, int planes);
