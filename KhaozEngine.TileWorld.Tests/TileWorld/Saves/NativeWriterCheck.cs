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

/// <summary>Has native code write every file of every finished save again, from the document as the save left it, and compares
/// it with what the save wrote. What a save refuses, native code has to refuse as well.</summary>
internal sealed class NativeWriterCheck
{
    readonly ConcurrentDictionary<string, string> _files = new(StringComparer.Ordinal), _notTaken = new(StringComparer.Ordinal);
    readonly ConcurrentQueue<string> _refused = new();
    readonly ConcurrentQueue<string> _problems = new();

    /// <summary>The key of each file that a save wrote and native code wrote as well.</summary>
    public IReadOnlyCollection<string> Files => [.. _files.Keys];

    /// <summary>Saves whose document the native store does not take, with the reason that it gives.</summary>
    public IReadOnlyDictionary<string, string> NotTaken => _notTaken;

    /// <summary>Saves of a world or a prefab that both sides refused.</summary>
    public IReadOnlyCollection<string> Refused => _refused;

    public IReadOnlyCollection<string> Problems => _problems;

    public Action<Exception?> Watch(StartedSave save)
    {
        TileWorldManifest? previous = Previous(save.Folder);
        Dictionary<string, DateTime> before = Times(save.Folder);
        return refusal =>
        {
            HashSet<string> written = [.. Times(save.Folder).Where(file => !before.TryGetValue(file.Key, out DateTime time) || time != file.Value).Select(file => file.Key)];
            try
            {
                if (refusal is not null) CheckRefused(save, refusal, previous);
                else if (save.Saved is TilePrefab prefab) CheckPrefab(save, prefab, written);
                else CheckWorld(save, (TileWorldDocument)save.Saved!, previous, written);
            }
            catch (Exception thrown) { _problems.Enqueue($"{save.Key}: {thrown}"); }
        };
    }

    /// <summary>The key of each file that a finished save wrote, as the receipt has it.</summary>
    public static IEnumerable<string> WrittenFiles(IReadOnlyDictionary<string, string> answers) => answers
        .Where(row => row.Value.StartsWith("new ", StringComparison.Ordinal) || row.Value.StartsWith("written ", StringComparison.Ordinal))
        .Select(row => row.Key).Where(key => answers[StepOf(answers, key)] == "saved");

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

    // A blocked file, an argument that is no world and a null in the manifest before never reach native code.
    void CheckRefused(StartedSave save, Exception refusal, TileWorldManifest? previous)
    {
        if (save.Saved is null || SaveRefusal.IsSystem(refusal) || refusal.InnerException is { } inner && SaveRefusal.IsSystem(inner) ||
            previous is not null && previous.Regions?.Contains(null!) != false) return;
        List<TileWriteRefusedException> native = [];
        if (save.Saved is TilePrefab prefab)
        {
            try { TileFileWriter.WritePrefab(prefab); }
            catch (TileWriteRefusedException thrown) { native.Add(thrown); }
        }
        else
        {
            var doc = (TileWorldDocument)save.Saved;
            WithPublished(save, doc, read =>
            {
                try { TileFileWriter.WriteManifest(read, UnloadedHashes(doc), previous?.Markers ?? []); }
                catch (TileWriteRefusedException thrown) { native.Add(thrown); }
                // A save names the first fault in the order in which the regions were added.
                foreach (RegionCoord key in doc.Regions.Keys)
                {
                    try { TileFileWriter.WriteRegion(read, key); }
                    catch (TileWriteRefusedException thrown) { native.Add(thrown); }
                }
            });
        }
        if (native.Exists(one => SameRefusal(refusal, one))) _refused.Enqueue(save.Key);
        else _problems.Enqueue($"{save.Key}: the save refused with {refusal.GetType().Name}: {refusal.Message}\n    native: {string.Join(", ", native.Select(one => one.Message))}");
    }

    static bool SameRefusal(Exception managed, TileWriteRefusedException native) => managed switch
    {
        TileWorldException world => IsWorld(native, world.Reason) && native.Region == world.Region && native.Plane == world.Plane && native.ObjectId == world.ObjectId,
        TileFoliageArgumentException foliage => IsWorld(native, foliage.Reason) && native.Plane == foliage.Plane,
        _ => native.Family == khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WRITE,
    };

    static bool IsWorld(TileWriteRefusedException native, TileWorldRefusal? reason) =>
        native.Family == khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WORLD && native.Reason == (uint?)reason;

    static List<TileWorldManifestRegion> UnloadedHashes(TileWorldDocument doc) =>
        [.. doc.UnloadedRegionHashes.Select(row => new TileWorldManifestRegion { Rx = row.Key.Rx, Rz = row.Key.Rz, Hash = row.Value })];

    void WithPublished(StartedSave save, TileWorldDocument doc, Action<TileNativeRead> check)
    {
        using TileNativeMirror mirror = doc.StartNativeMirror();
        TileNativeRead read;
        try { read = TileNativeMirror.Read(doc, null, TileReadScope.Full); }
        catch (Exception thrown)
        {
            _notTaken[save.Key] = thrown.GetType().Name;
            return;
        }
        using (read)
        {
            if (read.Reason == TileLiveIssue.None) check(read);
            else _notTaken[save.Key] = read.Reason.ToString();
        }
    }

    void CheckWorld(StartedSave save, TileWorldDocument doc, TileWorldManifest? previous, HashSet<string> written) =>
        WithPublished(save, doc, read =>
        {
            // What a save leaves alone keeps the hash that the last manifest has for it, whatever that is.
            List<TileWorldManifestRegion> hashes = UnloadedHashes(doc);
            foreach (TileRegion region in doc.Regions.Values)
            {
                string file = TileWorldFile.RegionPath(save.Folder, region.Coord);
                TileFileBytes native = TileFileWriter.WriteRegion(read, region.Coord);
                if (written.Contains(file))
                {
                    Compare(save, file, File.ReadAllBytes(file), native);
                    continue;
                }
                Same($"{save.Key}, region {region.Coord} that the save left alone", new TileRegionImage(region.Coord, region, TileReadScope.Full).WriteCanonical(), native);
                hashes.Add(previous!.Regions.Last(row => row.Rx == region.Coord.Rx && row.Rz == region.Coord.Rz));
            }
            string own = TileWorldFile.ManifestPath(save.Folder);
            Compare(save, own, File.ReadAllBytes(own), TileFileWriter.WriteManifest(read, hashes, previous?.Markers ?? []));
        });

    // As TileWorldFile.Save reads it: what is no JSON or cannot be read counts as none.
    static TileWorldManifest? Previous(string folder)
    {
        string path = TileWorldFile.ManifestPath(folder);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<TileWorldManifest>(File.ReadAllText(path), TileWorldJson.Manifest); }
        catch (Exception thrown) when (thrown is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    void Compare(StartedSave save, string file, byte[] managed, TileFileBytes native)
    {
        string key = SaveReceipt.Escape($"{save.Key}/{Path.GetRelativePath(save.Folder, file).Replace('\\', '/')}");
        if (!_files.TryAdd(key, native.Hash)) throw new InvalidOperationException($"{key} is compared twice");
        Same(key, managed, native);
    }

    void Same(string what, byte[] managed, TileFileBytes native)
    {
        if (native.Hash != Convert.ToHexStringLower(SHA256.HashData(native.Bytes))) _problems.Enqueue($"{what}: the hash is not that of the bytes");
        if (managed.AsSpan().SequenceEqual(native.Bytes)) return;
        int at = managed.AsSpan().CommonPrefixLength(native.Bytes);
        string Around(byte[] bytes) => Encoding.UTF8.GetString(bytes[Math.Max(0, at - 60)..Math.Min(bytes.Length, at + 60)]).Replace("\n", "\\n");
        _problems.Enqueue($"{what}: byte {at} of {managed.Length} and {native.Bytes.Length}\n    managed: ...{Around(managed)}...\n    native:  ...{Around(native.Bytes)}...");
    }

    static Dictionary<string, DateTime> Times(string folder) => Directory.Exists(folder)
        ? new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories).ToDictionary(file => file.FullName, file => file.LastWriteTimeUtc, StringComparer.Ordinal)
        : [];
}
