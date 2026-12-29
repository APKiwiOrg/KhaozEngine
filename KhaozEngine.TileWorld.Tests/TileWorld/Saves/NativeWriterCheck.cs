using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Has native code write the files of every save again and compares them, or the refusal, with the managed ones.</summary>
internal sealed class NativeWriterCheck
{
    static readonly string EmptyDigest = new('0', 64);

    readonly ConcurrentDictionary<string, string> _files = new(StringComparer.Ordinal), _notTaken = new(StringComparer.Ordinal);
    readonly ConcurrentQueue<string> _refused = new();
    readonly ConcurrentDictionary<string, string> _skipped = new(StringComparer.Ordinal);
    readonly ConcurrentQueue<string> _problems = new();

    /// <summary>The key of each file that a save wrote and native code wrote as well.</summary>
    public IReadOnlyCollection<string> Files => [.. _files.Keys];

    /// <summary>Saves whose document the native store does not take, with the reason that it gives.</summary>
    public IReadOnlyDictionary<string, string> NotTaken => _notTaken;

    /// <summary>Saves of a world or a prefab that both sides refused.</summary>
    public IReadOnlyCollection<string> Refused => _refused;

    public IReadOnlyDictionary<string, string> Skipped => _skipped;

    public IReadOnlyCollection<string> Problems => _problems;

    public Action<Exception?> Watch(StartedSave save)
    {
        var (previous, unknown) = save.Saved is TileWorldDocument ? Previous(save.Folder) : default;
        Dictionary<string, DateTime> before = Times(save);
        Dictionary<RegionCoord, TileWorldManifestRegion> carried = KeptRegions(save, previous, before);
        return refusal =>
        {
            HashSet<string> written = [.. Times(save).Where(file => !before.TryGetValue(file.Key, out DateTime time) || time != file.Value).Select(file => file.Key)];
            try
            {
                if (refusal is not null) CheckRefused(save, refusal, previous, carried);
                else if (save.Saved is TilePrefab prefab) CheckPrefab(save, prefab, written);
                else CheckWorld(save, (TileWorldDocument)save.Saved!, previous, unknown, written);
            }
            catch (Exception thrown) { _problems.Enqueue($"{save.Key}: {thrown}"); }
        };
    }

    /// <summary>The key of each file that a finished save wrote, as the receipt has it.</summary>
    public static IEnumerable<string> WrittenFiles(IReadOnlyDictionary<string, string> answers) => answers
        .Where(row => row.Value.StartsWith("new ", StringComparison.Ordinal) || row.Value.StartsWith("written ", StringComparison.Ordinal))
        .Select(row => (File: row.Key, Step: StepOf(answers, row.Key)))
        .Where(row => answers[row.Step] == "saved" && row.File != row.Step + "/.tileworld-save.lock")
        .Select(row => row.File);

    /// <summary>The save that a file belongs to: the nearest row above it.</summary>
    public static string StepOf(IReadOnlyDictionary<string, string> answers, string file)
    {
        string step = file;
        do step = step[..step.LastIndexOf('/')];
        while (!answers.ContainsKey(step));
        return step;
    }

    void CheckPrefab(StartedSave save, TilePrefab prefab, HashSet<string> written)
    {
        foreach (string file in written) Compare(save, file, File.ReadAllBytes(file), TileFileWriter.WritePrefab(prefab));
    }

    void CheckRefused(StartedSave save, Exception refusal, TileWorldManifest? previous,
        Dictionary<RegionCoord, TileWorldManifestRegion> carried)
    {
        string key = SaveReceipt.Escape(save.Key);
        if (SkipReason(refusal, previous) is { } skip)
        {
            _skipped[key] = skip;
            return;
        }
        if (save.Saved is TilePrefab prefab)
        {
            TileWriteRefusedException? native = RefusalOf(default, _ => TileFileWriter.WritePrefab(prefab));
            if (CheckRefusal(save.Key, save, refusal, native)) _refused.Enqueue(key);
            return;
        }
        var doc = (TileWorldDocument)save.Saved!;
        if (refusal is TileFoliageArgumentException && doc.Regions.Values.Any(region => region.Planes.Length != doc.PlaneCount))
        {
            // Handover refuses the mismatched bodies before the writer can check the foliage.
            var manifestOnly = new TileWorldDocument { PlaneCount = doc.FoliageLayers.Max(layer => layer.Plane) + 1 };
            foreach (var layer in doc.FoliageLayers) manifestOnly.SetFoliageLayer(layer);
            manifestOnly.PlaneCount = doc.PlaneCount;
            WithVersion(save, manifestOnly, CheckManifest, refusal);
            return;
        }
        WithVersion(save, doc, read =>
        {
            CheckManifest(read);
            foreach (TileRegion region in doc.Regions.Values.Where(region => !carried.ContainsKey(region.Coord)))
                CheckRefusedRegion(save, doc.PlaneCount, region, refusal, read);
        }, refusal);

        void CheckManifest(TileVersionHold read)
        {
            TileWriteRefusedException? manifest = RefusalOf(read, lease =>
                TileFileWriter.WriteManifest(lease, [.. UnloadedHashes(doc), .. carried.Values], previous?.Markers ?? []));
            if (CheckRefusal($"{save.Key} manifest", save, refusal, manifest)) _refused.Enqueue(key);
        }
    }

    static string? SkipReason(Exception refusal, TileWorldManifest? previous) => refusal switch
    {
        ArgumentNullException { ParamName: "doc" or "directory" or "prefab" } argument => $"missing {argument.ParamName}",
        ArgumentException { ParamName: "directory" } => "blank directory",
        TileWorldException { Reason: TileWorldRefusal.WorldStaleRegionDeleteFailed, InnerException: { } inner }
            when SaveRefusal.IsSystem(inner) => "filesystem deletion",
        TileWorldException { Reason: TileWorldRefusal.WorldSaveLockUnavailable, InnerException: { } inner }
            when SaveRefusal.IsSystem(inner) => "filesystem write",
        TileWorldException { Reason: TileWorldRefusal.RegionHashMismatch } => "carried region changed on disk",
        _ when SaveRefusal.IsSystem(refusal) => "filesystem write",
        NullReferenceException when previous is not null && previous.Regions?.Contains(null!) != false => "old region list",
        _ => null,
    };

    void CheckRefusedRegion(StartedSave save, int planeCount, TileRegion region, Exception first, TileVersionHold read)
    {
        string key = $"{save.Key} region {region.Coord}";
        Exception? expected = first switch
        {
            TileWorldException world when world.Region == region.Coord => world,
            NullReferenceException or InvalidOperationException when save.Refusal?.Region == region.Coord => first,
            _ => null,
        };
        byte[] canonical = [];
        if (expected is null)
        {
            canonical = TileRegionFile.PreviewCanonical(region);
            try { TileRegionFile.Parse(canonical, region.Coord, planeCount, key); }
            catch (TileWorldException thrown) { expected = thrown; }
        }
        if (expected is not null)
            CheckRefusal(key, save, expected, RefusalOf(read, lease => TileFileWriter.WriteRegion(lease, region.Coord)));
        else
            Same(key, canonical, TileFileWriter.WriteRegion(read, region.Coord), regionFile: true);
    }

    static TileWriteRefusedException? RefusalOf(TileVersionHold read, Func<TileVersionHold, TileFileBytes> write)
    {
        try { write(read); return null; }
        catch (TileWriteRefusedException thrown) { return thrown; }
    }

    bool CheckRefusal(string what, StartedSave save, Exception managed, TileWriteRefusedException? native)
    {
        if (native is not null && SameRefusal(save, managed, native)) return true;
        string actual = native is null ? "success" :
            $"family {native.Family}, reason {native.Reason}, region {native.Region}, field {native.Field}";
        _problems.Enqueue($"{what}: {managed.GetType().Name}, {managed.Message}; native: {actual}");
        return false;
    }

    static bool SameRefusal(StartedSave save, Exception managed, TileWriteRefusedException native) => managed switch
    {
        TileWorldException { Reason: TileWorldRefusal.ManifestTileSizeInvalid, TileSize: float size } when !float.IsFinite(size) =>
            At(native, khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE, save.Refusal),
        TileWorldException world => IsWorld(native, world.Reason) && native.Region == world.Region && native.Plane == world.Plane && native.ObjectId == world.ObjectId,
        TileFoliageArgumentException foliage => IsWorld(native, foliage.Reason) && native.Plane == foliage.Plane,
        NullReferenceException => At(native, khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_SLOT_EMPTY, save.Refusal),
        ArgumentNullException { ParamName: "key" } when save.Refusal is { } location => At(native,
            location.Field is null ? khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_MARKER_NAME_MISSING : khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_SLOT_EMPTY, location),
        ArgumentNullException { ParamName: "source" } when save.Saved is TilePrefab =>
            IsWrite(native, khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING) && native.Region is null && native.Field is null,
        ArgumentNullException => false,
        ArgumentException => At(native, khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE, save.Refusal),
        InvalidOperationException => At(native, khaoz_tiles_write_reason.KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE, save.Refusal),
        _ => false,
    };

    static bool At(TileWriteRefusedException native, khaoz_tiles_write_reason reason, WriteLocation? location) =>
        location is not null && IsWrite(native, reason) && native.Region == location.Region && native.Field == location.Field;

    static bool IsWrite(TileWriteRefusedException native, khaoz_tiles_write_reason reason) =>
        native.Family == khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WRITE && native.Reason == (uint)reason;

    static Dictionary<RegionCoord, TileWorldManifestRegion> KeptRegions(StartedSave save, TileWorldManifest? previous,
        Dictionary<string, DateTime> before)
    {
        var kept = new Dictionary<RegionCoord, TileWorldManifestRegion>();
        if (save.Force || save.Saved is not TileWorldDocument doc || previous?.Regions is not { } rows) return kept;
        foreach (TileWorldManifestRegion? row in rows)
        {
            if (row is null) continue;
            var coord = new RegionCoord(row.Rx, row.Rz);
            if (doc.GetRegion(coord) is { Dirty: false } && before.ContainsKey(TileWorldFile.RegionPath(save.Folder, coord)))
                kept[coord] = row;
        }
        return kept;
    }

    static bool IsWorld(TileWriteRefusedException native, TileWorldRefusal? reason) =>
        native.Family == khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WORLD && native.Reason == (uint?)reason;

    static List<TileWorldManifestRegion> UnloadedHashes(TileWorldDocument doc) =>
        [.. doc.UnloadedRegionHashes.Select(row => new TileWorldManifestRegion { Rx = row.Key.Rx, Rz = row.Key.Rz, Hash = row.Value })];

    void WithVersion(StartedSave save, TileWorldDocument doc, Action<TileVersionHold> check, Exception? expected = null)
    {
        var world = TileNativeWorld.Of(doc);
        try
        {
            TileVersion version;
            try { version = world.Ask(); }
            catch (TileWorldException thrown) when (expected is TileWorldException managed &&
                managed.Reason == TileWorldRefusal.RegionPlaneCountMismatch && thrown.Reason == managed.Reason &&
                thrown.Region == managed.Region && thrown.ActualPlaneCount == managed.ActualPlaneCount &&
                thrown.ExpectedPlaneCount == managed.ExpectedPlaneCount)
            {
                _refused.Enqueue(SaveReceipt.Escape(save.Key));
                return;
            }
            catch (Exception thrown)
            {
                _notTaken[SaveReceipt.Escape(save.Key)] = thrown.GetType().Name;
                return;
            }
            using var read = version.Hold();
            check(read);
        }
        finally { world.End(); }
    }

    void CheckWorld(StartedSave save, TileWorldDocument doc, TileWorldManifest? previous, bool unknown, HashSet<string> written) =>
        WithVersion(save, doc, read =>
        {
            // What a save leaves alone keeps the hash that the last manifest has for it, whatever that is.
            List<TileWorldManifestRegion> hashes = UnloadedHashes(doc);
            foreach (TileRegion region in doc.Regions.Values)
            {
                string file = TileWorldFile.RegionPath(save.Folder, region.Coord);
                TileFileBytes native = TileFileWriter.WriteRegion(read, region.Coord);
                if (written.Contains(file))
                {
                    Compare(save, file, File.ReadAllBytes(file), native, regionFile: true);
                    continue;
                }
                Same($"{save.Key}, region {region.Coord} that the save left alone", TileRegionFile.PreviewCanonical(region), native, regionFile: true);
                hashes.Add(previous!.Regions.Last(row => row.Rx == region.Coord.Rx && row.Rz == region.Coord.Rz));
            }
            string own = TileWorldFile.ManifestPath(save.Folder);
            List<TileWorldManifestMarker> markers = previous?.Markers ?? [];
            if (unknown && doc.Source is { } source)
                markers = [.. source.MarkerEntries.Select(marker => new TileWorldManifestMarker
                {
                    Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane, Tags = marker.Tags?.ToList(),
                })];
            Compare(save, own, File.ReadAllBytes(own), TileFileWriter.WriteManifest(read, hashes, markers));
        });

    static (TileWorldManifest? Manifest, bool Unknown) Previous(string folder)
    {
        string path = TileWorldFile.ManifestPath(folder);
        try
        {
            var manifest = JsonSerializer.Deserialize<TileWorldManifest>(File.ReadAllText(path), TileWorldJson.Manifest);
            return manifest?.Markers is null ? (null, true) : (manifest, false);
        }
        catch (Exception thrown) when (thrown is FileNotFoundException or DirectoryNotFoundException) { return (null, false); }
        catch (Exception thrown) when (thrown is JsonException or IOException or UnauthorizedAccessException) { return (null, true); }
    }

    void Compare(StartedSave save, string file, byte[] managed, TileFileBytes native, bool regionFile = false)
    {
        string name = save.File is null ? Path.GetRelativePath(save.Folder, file).Replace('\\', '/') : "file";
        string key = SaveReceipt.Escape($"{save.Key}/{name}");
        if (!_files.TryAdd(key, native.Hash)) throw new InvalidOperationException($"{key} is compared twice");
        Same(key, managed, native, regionFile);
    }

    void Same(string what, byte[] managed, TileFileBytes native, bool regionFile)
    {
        string expectedDigest = regionFile ? Convert.ToHexStringLower(SHA256.HashData(native.Bytes)) : EmptyDigest;
        if (native.Hash != expectedDigest) _problems.Enqueue($"{what}: unexpected file digest");
        if (managed.AsSpan().SequenceEqual(native.Bytes)) return;
        int at = managed.AsSpan().CommonPrefixLength(native.Bytes);
        string Around(byte[] bytes) => Encoding.UTF8.GetString(bytes[Math.Max(0, at - 60)..Math.Min(bytes.Length, at + 60)]).Replace("\n", "\\n");
        _problems.Enqueue($"{what}: byte {at} of {managed.Length} and {native.Bytes.Length}\n    managed: ...{Around(managed)}...\n    native:  ...{Around(native.Bytes)}...");
    }

    static Dictionary<string, DateTime> Times(StartedSave save)
    {
        if (save.File is { } file) return File.Exists(file) ? new() { [file] = File.GetLastWriteTimeUtc(file) } : [];
        return SaveCase.Entries(save.Folder).OfType<FileInfo>().ToDictionary(file => file.FullName, file => file.LastWriteTimeUtc, StringComparer.Ordinal);
    }
}
