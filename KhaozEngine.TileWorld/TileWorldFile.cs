using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

/// <summary>Save/load of the one on-disk form: a directory with <c>world.json</c> and
/// <c>regions/r_&lt;rx&gt;_&lt;rz&gt;.json</c>. Every file lands via tmp + rename, the manifest last, and every
/// region's bytes are hashed against the manifest on load, so a torn write is refused with
/// <see cref="TileWorldRefusal.RegionHashMismatch"/> rather than loaded as a subtly different world.
/// <see cref="TileWorldException.Region"/>, <see cref="TileWorldException.SourceName"/>,
/// <see cref="TileWorldException.ExpectedHash"/> and <see cref="TileWorldException.ActualHash"/> identify
/// the mismatch. That is DETECTION, not rollback: region bytes are overwritten in place, so a save
/// interrupted part way through leaves the regions it already replaced replaced.</summary>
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

    /// <summary>Writes dirty regions (all when <paramref name="force"/>), removes files of regions the document
    /// no longer has, then the manifest. Clears <see cref="TileRegion.Dirty"/> on what it wrote. Before writing
    /// anything it refuses a document a load would reject: a region whose plane count disagrees with the
    /// document's, or an object or marker anchored outside its own region or on a plane the world does not
    /// have. A stale-file deletion failure uses <see cref="TileWorldRefusal.WorldStaleRegionDeleteFailed"/>
    /// with the file's <see cref="TileWorldException.SourceName"/>, <see cref="TileWorldException.Region"/>
    /// and original <see cref="Exception.InnerException"/>.</summary>
    public static void Save(TileWorldDocument doc, string directory, bool force = false)
        => Save(doc, directory, force, replace: false);

    /// <summary>Saves a tile world, with explicit replacement available for a fully loaded world.</summary>
    public static void Save(TileWorldDocument doc, string directory, bool force, bool replace)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (TilePendingSave.Backend is { } backend)
        {
            using var lease = TileSaveLock.AcquireForSave(directory, create: true);
            using var pending = TilePendingSave.Prepare(doc, lease, backend, force, replace);
            pending.ThrowIfFailed(pending.Commit());
            return;
        }
        if (replace) throw new NotSupportedException("Replacing a changed world requires the new save writer.");
        SaveWithLock(doc, directory, force);
    }

    internal static bool SaveWithLock(TileWorldDocument doc, string directory, bool force, TileSaveFault fault = default)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        doc.ValidateFoliageLayers();
        ValidateRegions(doc);
        fault.ThrowAt(TileSaveStep.Lock);
        using var lease = TileSaveLock.Acquire(directory, create: true);
        SaveLocked(doc, lease, force, fault);
        return lease.Exclusive;
    }

    internal static void SaveLocked(TileWorldDocument doc, TileSaveLock lease, bool force, TileSaveFault fault = default)
    {
        string directory = lease.AbsoluteDirectory;
        string logicalDirectory = lease.Directory;
        fault.ThrowAt(TileSaveStep.Recover);
        lease.Finish(verify: false);
        fault.ThrowAt(TileSaveStep.Links);
        fault.ThrowAt(TileSaveStep.Limits);
        string manifestPath = ManifestPath(directory);
        string manifestSource = ManifestPath(logicalDirectory);
        if (doc.PlaneCount > TileWriteBudget.Planes)
            throw TileWriteBudget.Limit(manifestSource, "planeCount", doc.PlaneCount, TileWriteBudget.Planes);
        if (!float.IsFinite(doc.TileSize))
            throw new TileWorldException(TileWorldRefusal.ManifestTileSizeInvalid, $"{manifestSource}: tileSize must be finite.")
            { SourceName = manifestSource, Field = "tileSize", TileSize = doc.TileSize };
        var (before, manifestError) = ReadPreviousManifest(logicalDirectory, directory, fault);
        Dictionary<RegionCoord, string> previous = PreviousHashes(before);
        var hashes = new Dictionary<RegionCoord, string>(doc.UnloadedRegionHashes);
        if (manifestError is not null && hashes.Count != 0 && doc.Source is null)
            throw new TileWorldException(TileWorldRefusal.ManifestReadFailed,
                $"{manifestSource}: cannot recover the marker index for unloaded regions without their source.", manifestError)
            { SourceName = manifestSource };
        CheckCarriedRegions(directory, logicalDirectory, previous, hashes, manifestError is not null);
        var written = new List<PendingRegion>();
        foreach (TileRegion region in doc.Regions.Values)
        {
            string path = RegionPath(directory, region.Coord);
            if (!region.Dirty && !force && previous.TryGetValue(region.Coord, out string? prior) && File.Exists(path))
            {
                hashes[region.Coord] = prior;
                continue;
            }
            byte[]? measured = null;
            if (TileWriteBudget.Region(region).NeedsExact(TileWriteBudget.RegionBytes))
            {
                measured = TileRegionFile.PreviewCanonical(region);
                TileWriteBudget.Check(measured, TileWriteBudget.RegionBytes, RegionPath(logicalDirectory, region.Coord), region.Coord);
            }
            hashes[region.Coord] = TileSaveManifest.PlaceholderHash;
            written.Add(new(region, path, measured));
        }

        var manifest = PrepareManifest(doc, hashes);
        manifest.Markers = BuildMarkerIndex(doc, before, manifestError is not null ? doc.Source : null, hashes);
        var prepared = new TileSaveManifest(manifest, manifestSource, written.Count);

        string regionsDir = Path.Combine(directory, RegionsDirectoryName);
        Directory.CreateDirectory(regionsDir);
        foreach (var pending in written)
        {
            fault.ThrowAt(TileSaveStep.Region, pending.Region.Coord);
            byte[] bytes = pending.Measured ?? TileRegionFile.PreviewCanonical(pending.Region);
            prepared.SetRegionHash(pending.Region.Coord, TileWorldHash.OfRegionBytes(bytes));
            WriteAtomic(pending.Path, bytes);
        }
        DeleteStaleRegions(regionsDir, logicalDirectory, hashes, fault);
        fault.ThrowAt(TileSaveStep.Manifest);
        WriteAtomic(manifestPath, prepared.Bytes);
        fault.ThrowAt(TileSaveStep.Release);
        // A retry needs the dirty regions until the manifest names their new bytes.
        // Clearing them early could make a retry retain the old manifest hashes.
        foreach (var pending in written)
        {
            pending.Region.Trim();
            pending.Region.Dirty = false;
        }
    }

    private readonly record struct PendingRegion(TileRegion Region, string Path, byte[]? Measured);

    private static void ValidateRegions(TileWorldDocument doc)
    {
        foreach (TileRegion region in doc.Regions.Values)
        {
            if (region.Planes.Length != doc.PlaneCount)
                throw new TileWorldException(TileWorldRefusal.RegionPlaneCountMismatch, $"region {region.Coord}: has {region.Planes.Length} planes, the document has {doc.PlaneCount}, refusing to save an inconsistent world")
                { Region = region.Coord, ActualPlaneCount = region.Planes.Length, ExpectedPlaneCount = doc.PlaneCount };
            TileRect rect = region.Coord.Rect;
            foreach (TileObject o in region.Objects)
            {
                if (!rect.Contains(o.X, o.Z))
                    throw new TileWorldException(TileWorldRefusal.RegionObjectOutsideBounds, $"region {region.Coord}: object {o.Id} '{TileRefusalDetails.Preview(o.ArchetypeId)}' is anchored at ({o.X}, {o.Z}), outside its own region, refusing to save a world no load would accept")
                    { Region = region.Coord, ObjectId = o.Id, ArchetypeId = o.ArchetypeId, Tile = o.Coord };
                if ((uint)o.Plane >= (uint)doc.PlaneCount)
                    throw new TileWorldException(TileWorldRefusal.RegionObjectPlaneOutsideRange, $"region {region.Coord}: object {o.Id} '{TileRefusalDetails.Preview(o.ArchetypeId)}' is on plane {o.Plane}, the document has {doc.PlaneCount}, refusing to save a world no load would accept")
                    { Region = region.Coord, ObjectId = o.Id, ArchetypeId = o.ArchetypeId, Plane = o.Plane, PlaneCount = doc.PlaneCount };
            }
            foreach (TileMarker m in region.Markers)
            {
                if (!rect.Contains(m.X, m.Z))
                    throw new TileWorldException(TileWorldRefusal.RegionMarkerOutsideBounds, $"region {region.Coord}: marker '{TileRefusalDetails.Preview(m.Name)}' is at ({m.X}, {m.Z}), outside its own region, refusing to save a world no load would accept")
                    { Region = region.Coord, MarkerName = m.Name, Tile = m.Coord };
                if ((uint)m.Plane >= (uint)doc.PlaneCount)
                    throw new TileWorldException(TileWorldRefusal.RegionMarkerPlaneOutsideRange, $"region {region.Coord}: marker '{TileRefusalDetails.Preview(m.Name)}' is on plane {m.Plane}, the document has {doc.PlaneCount}, refusing to save a world no load would accept")
                    { Region = region.Coord, MarkerName = m.Name, Plane = m.Plane, PlaneCount = doc.PlaneCount };
            }
        }
    }

    private static void CheckCarriedRegions(string directory, string logicalDirectory,
        Dictionary<RegionCoord, string> previous, Dictionary<RegionCoord, string> carried, bool unknownManifest)
    {
        foreach (var (coord, expected) in carried)
        {
            if (!unknownManifest && (!previous.TryGetValue(coord, out string? saved) ||
                string.Equals(expected, saved, StringComparison.OrdinalIgnoreCase)))
                continue;
            string source = RegionPath(logicalDirectory, coord);
            string actual;
            try
            {
                using var stream = File.OpenRead(RegionPath(directory, coord));
                long size = stream.Length;
                if (size > TileWriteBudget.RegionBytes)
                    throw TileWriteBudget.Limit(source, "bytes", size, TileWriteBudget.RegionBytes, coord);
                byte[] bytes = GC.AllocateUninitializedArray<byte>((int)size);
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1) throw new IOException("The region grew while it was being read.");
                actual = TileWorldHash.OfRegionBytes(bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new TileWorldException(TileWorldRefusal.RegionReadFailed, $"{source}: cannot read the carried region.", ex)
                { SourceName = source, Region = coord, ExpectedHash = expected };
            }
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new TileWorldException(TileWorldRefusal.RegionHashMismatch,
                    $"{source}: the region bytes differ from the carried hash. This can happen after another writer saves or after unloading a hand-formatted region. Reopen the world or save a fully loaded world elsewhere.")
                { SourceName = source, Region = coord, ExpectedHash = expected, ActualHash = actual };
        }
    }

    private static void DeleteStaleRegions(string regionsDir, string logicalDirectory,
        Dictionary<RegionCoord, string> hashes, TileSaveFault fault)
    {
        var stale = new List<(string Path, RegionCoord Coord)>();
        foreach (string path in Directory.EnumerateFiles(regionsDir, "r_*.json"))
            if (TryParseRegionFileName(Path.GetFileName(path), out RegionCoord coord) && !hashes.ContainsKey(coord))
                stale.Add((path, coord));
        foreach (var (path, coord) in stale)
        {
            fault.ThrowAt(TileSaveStep.Delete, coord);
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw StaleRegionDeleteFailure(RegionPath(logicalDirectory, coord), coord, ex);
            }
        }

    }

    private static TileWorldManifest PrepareManifest(TileWorldDocument doc, Dictionary<RegionCoord, string> hashes) =>
        new()
        {
            Schema = SchemaUri,
            FormatVersion = CurrentFormatVersion,
            Id = doc.Id,
            DisplayName = doc.DisplayName,
            TileSize = doc.TileSize,
            PlaneCount = doc.PlaneCount,
            PlaneHeight = doc.PlaneHeight,
            CatalogPaths = doc.CatalogPaths.ToList(),
            NextObjectId = doc.NextObjectId,
            Regions = hashes.OrderBy(k => k.Key.Rz).ThenBy(k => k.Key.Rx)
                .Select(k => new TileWorldManifestRegion { Rx = k.Key.Rx, Rz = k.Key.Rz, Hash = k.Value }).ToList(),
            FoliageLayers = doc.FoliageLayers.Count == 0 ? null : doc.FoliageLayers.Select(FoliageToDto).ToList(),
            Clearance = doc.Clearance is null ? null : ClearanceToDto(doc.Clearance),
        };

    /// <summary>Loads the manifest and every hash-checked region through native worlddata, with file refusals reported by <see cref="TileWorldException"/>.</summary>
    public static TileWorldDocument Load(string directory, TileWorldLoadOptions? options = null) =>
        LoadWithRegionReader(directory, options, TileRegionDiskReader.Load, trackSaveState: TilePendingSave.Backend is not null);

    internal static TileWorldDocument LoadWithRegionReader(string directory, TileWorldLoadOptions? options,
        TileRegionReader readRegion, string? absoluteDirectory = null, bool trackSaveState = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        absoluteDirectory ??= Path.GetFullPath(directory);
        TileLoadedManifest manifest;
        using (var capture = TileManifestCapture.Read(directory, absoluteDirectory))
            manifest = capture.Open(options, trackSaveState);
        try { return LoadRegions(manifest); }
        catch (TileWorldException first) when (first.Reason is TileWorldRefusal.RegionReadFailed or TileWorldRefusal.RegionHashMismatch)
        {
            TileLoadedManifest next;
            using (var second = CaptureAgain(directory, absoluteDirectory))
            {
                if (second is null || second.ReadRevision() == manifest.Revision) throw;
                next = second.Open(options, trackSaveState);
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

    /// <summary>Exercises empty-result admission without changing the serializer or its non-null JSON root.</summary>
    internal static void ReadEmptyManifestForTests(TileWorldManifest? result, string sourceName) =>
        _ = RequireManifestResult(result, sourceName);

    static TileWorldManifest RequireManifestResult(TileWorldManifest? result, string path) =>
        result ?? throw new TileWorldException(TileWorldRefusal.ManifestEmpty, $"{path}: empty manifest")
        { SourceName = path };

    /// <summary>Exercises the stale-delete failure translation without platform-specific locks or permissions.
    /// The supplied cause is the value received after the production I/O exception filter.</summary>
    internal static void FailStaleRegionDeleteForTests(string sourceName, RegionCoord region, Exception cause) =>
        throw StaleRegionDeleteFailure(sourceName, region, cause);

    static TileWorldException StaleRegionDeleteFailure(string stale, RegionCoord region, Exception ex) =>
        new(TileWorldRefusal.WorldStaleRegionDeleteFailed, $"{stale}: cannot delete the file of a region the world no longer has. {ex.Message}", ex)
        { SourceName = stale, Region = region };

    static (TileWorldManifest? Manifest, Exception? Error) ReadPreviousManifest(
        string logicalDirectory, string directory, TileSaveFault fault)
    {
        try
        {
            fault.ThrowAt(TileSaveStep.PreviousManifest);
            using var capture = TileManifestCapture.Read(logicalDirectory, directory);
            var manifest = JsonSerializer.Deserialize<TileWorldManifest>(capture.ReadOriginalText(), TileWorldJson.Manifest);
            return manifest?.Markers is null
                ? (null, new JsonException("The previous manifest has no object or no marker list."))
                : (manifest, null);
        }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.ManifestReadFailed &&
            ex.InnerException is FileNotFoundException or DirectoryNotFoundException) { return (null, null); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or TileWorldException)
        {
            return (null, ex.InnerException ?? ex);
        }
    }

    static Dictionary<RegionCoord, string> PreviousHashes(TileWorldManifest? previous)
    {
        var result = new Dictionary<RegionCoord, string>();
        if (previous is null) return result;
        foreach (TileWorldManifestRegion r in previous.Regions) result[new RegionCoord(r.Rx, r.Rz)] = r.Hash;
        return result;
    }

    // The marker index, DERIVED from the regions the way the collision map is. A save usually holds only some of
    // the world's regions in memory, so the index is the union of two halves: every marker of every LOADED region,
    // rebuilt from what that region carries right now, plus the previous manifest's rows for regions this save
    // never materialised. Without the second half a streaming editor that touched one region would silently drop
    // the marker index for the rest of the world.
    //
    // Sorted by name and keyed by it, because a marker name is document-unique and the write has to be canonical.
    // A loaded region OUTRANKS a carried-forward row of the same name: the region in memory is the live truth and
    // the manifest row is a copy of what a file said last time. Rows naming a region the world no longer has are
    // dropped with it.
    static List<TileWorldManifestMarker> BuildMarkerIndex(TileWorldDocument doc, TileWorldManifest? previous,
        TileWorldSource? carriedSource, Dictionary<RegionCoord, string> hashes)
    {
        var byName = new SortedDictionary<string, TileWorldManifestMarker>(StringComparer.Ordinal);
        foreach (TileWorldManifestMarker m in previous?.Markers ?? new List<TileWorldManifestMarker>())
        {
            if (Carried(m.X, m.Z)) byName[m.Name] = m;
        }
        if (carriedSource is not null)
            foreach (TileMarker m in carriedSource.MarkerEntries)
                if (Carried(m.X, m.Z)) byName[m.Name] = MarkerRow(m);
        foreach (TileRegion region in doc.Regions.Values.OrderBy(r => r.Coord.Rz).ThenBy(r => r.Coord.Rx))
            foreach (TileMarker m in region.Markers)
            {
                if (m.Name is null)
                    throw new ArgumentNullException("key", $"Region {region.Coord} has a marker without a name at ({m.X}, {m.Z}), plane {m.Plane}.");
                byName[m.Name] = MarkerRow(m);
            }
        return byName.Values.ToList();

        bool Carried(int x, int z)
        {
            RegionCoord home = RegionCoord.Of(x, z);
            return !doc.Regions.ContainsKey(home) && hashes.ContainsKey(home);
        }
    }

    private static TileWorldManifestMarker MarkerRow(TileMarker marker) => new()
    {
        Name = marker.Name,
        X = marker.X,
        Z = marker.Z,
        Plane = marker.Plane,
        Tags = marker.Tags?.ToList(),
    };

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

    internal static bool TryParseRegionFileName(string name, out RegionCoord c)
    {
        c = default;
        if (!name.StartsWith("r_", StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal)) return false;
        string[] parts = name[2..^5].Split('_');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int rx)
            || !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int rz)) return false;
        // The name must be exactly the one this engine writes for that coordinate. "r_+1_2.json" and
        // "r_01_2.json" both parse to (1, 2), and treating either as region (1, 2) would let the stale sweep
        // delete a file the manifest never named.
        var parsed = new RegionCoord(rx, rz);
        if (!string.Equals(RegionFileName(parsed), name, StringComparison.Ordinal)) return false;
        c = parsed;
        return true;
    }
}

internal enum TileSaveStep { None, Lock, Recover, Links, Limits, Region, Delete, Manifest, Release, PreviousManifest }

internal readonly record struct TileSaveFault(TileSaveStep Step, RegionCoord? Region = null)
{
    internal void ThrowAt(TileSaveStep step, RegionCoord? region = null)
    {
        if (Step == step && Region == region)
            throw new IOException($"Injected tile save failure at {step}.");
    }
}

internal delegate TileRegionFileRead TileRegionReader(string directory, string absoluteDirectory, RegionCoord coord, string? expectedHash, int planes);
