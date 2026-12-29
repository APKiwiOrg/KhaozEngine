using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>One script over folders of its own, with a record of what each save leaves on the disk.</summary>
internal sealed partial class SaveCase
{
    /// <summary>The last part of the key of a script that did not come to its end.</summary>
    public const string Stopped = "script stopped";

    static readonly DateTime Old = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    readonly SaveReceipt _receipt;
    readonly string _key, _root;
    readonly Dictionary<string, string> _known = new(StringComparer.Ordinal); // What a file holds, as long as its old time stands.
    readonly Dictionary<string, DateTime> _times = new(StringComparer.Ordinal); // An old time for each path: a rename takes the time along.
    readonly Dictionary<string, string> _worldFolders = new(StringComparer.Ordinal);

    int _loads, _setups;

    SaveCase(SaveReceipt receipt, string key, string root) => (_receipt, _key, _root) = (receipt, key, root);

    public static void Run(SaveReceipt receipt, string scratch, string key, Action<SaveCase> script)
    {
        string root = Path.Combine(scratch, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { script(new SaveCase(receipt, key, root)); }
        catch (Exception thrown) { receipt.Add($"{key}/{Stopped}", SaveRefusal.Describe(thrown, root)); }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception held) when (SaveRefusal.IsSystem(held)) { } // The owner of the scratch folder clears it too.
        }
    }

    public string World => Folder("world");

    public string Folder(string name) => Path.Combine(_root, name);

    public string RegionFile(int rx, int rz, string folder = "world") => TileWorldFile.RegionPath(Folder(folder), new RegionCoord(rx, rz));

    public string Manifest(string folder = "world") => TileWorldFile.ManifestPath(Folder(folder));

    /// <summary>Deletes the folder of a world, so that the next save counts as the first one there.</summary>
    public void DeleteFolder(string folder = "world")
    {
        Directory.Delete(Folder(folder), recursive: true);
        _worldFolders.Remove(Rooted(folder));
    }

    public void Answer(string step, string answer) => _receipt.Add($"{_key}/{step}", answer);

    /// <summary>Runs an edit and records it only when it is refused.</summary>
    public void Try(string step, Action edit)
    {
        try { edit(); }
        catch (Exception thrown) { Refused($"{step}/edit", thrown); }
    }

    internal void StartWalk(TileEditingDocument editor) => _receipt.WalkStarted?.Invoke(_key, editor);

    internal void WalkEdit(string step, WalkEditKind kind, TileEditingDocument editor, Func<bool> edit)
    {
        string? label = kind == WalkEditKind.Undo ? editor.History.UndoLabel :
            kind == WalkEditKind.Redo ? editor.History.RedoLabel : null;
        bool applied = false;
        Exception? refusal = null;
        try { applied = edit(); }
        catch (Exception thrown)
        {
            refusal = thrown;
            Refused($"{step}/edit", thrown);
        }
        _receipt.WalkEdited?.Invoke(new(_key, $"{_key}/{step}", kind, label, editor, applied, refusal));
    }

    public void Save(string step, TileWorldDocument doc, bool force = false, string folder = "world", Func<IDisposable>? blocked = null,
        WriteLocation? refusal = null, bool allowsLateRefusal = false) =>
        Watch(step, folder, () => TileWorldFile.Save(doc, Folder(folder), force), blocked, doc, force, refusal: refusal, allowsLateRefusal: allowsLateRefusal);

    public void SavePrefab(string step, TilePrefab prefab, string name = "prefab.json") =>
        Watch(step, "prefabs", () => TilePrefabFile.Save(prefab, Path.Combine(Folder("prefabs"), name)), saved: prefab);

    public void SetUp(TileWorldDocument doc, string folder = "world") =>
        RequireSaved(Watch($"setup {++_setups}", folder, () => TileWorldFile.Save(doc, Folder(folder)), saved: doc));

    static void RequireSaved(Exception? refusal)
    {
        if (refusal is not null) ExceptionDispatchInfo.Throw(refusal);
    }

    /// <summary>Records a save and what became of its observed files.</summary>
    public Exception? Watch(string step, string folder, Action save, Func<IDisposable>? blocked = null,
        object? saved = null, bool force = false, string? fileToWatch = null, WriteLocation? refusal = null,
        bool allowsLateRefusal = false)
    {
        string root = Rooted(folder);
        var before = new HashSet<string>(StringComparer.Ordinal);
        foreach (FileInfo file in Entries(root, fileToWatch).OfType<FileInfo>())
        {
            before.Add(file.FullName);
            if (file.LastWriteTimeUtc == TimeOf(file.FullName)) continue;
            _known.Remove(file.FullName);
            file.LastWriteTimeUtc = TimeOf(file.FullName);
        }
        string key = $"{_key}/{step}";
        if (saved is TileWorldDocument)
        {
            _worldFolders.TryAdd(root, SaveReceipt.Escape(key));
            string[] direct = [.. before.Where(file => Path.GetDirectoryName(file) == root)
                .Select(file => SaveReceipt.Escape(Path.GetFileName(file))).Order(StringComparer.Ordinal)];
            _receipt.ObserveWorld(new(SaveReceipt.Escape(key), _worldFolders[root], direct, allowsLateRefusal));
        }
        Action<Exception?>? ended = _receipt.StartSave(new(key, root, saved, force, fileToWatch, refusal));
        Exception? thrownBySave = null;
        using (blocked?.Invoke())
        {
            try
            {
                save();
                Answer(step, "saved");
            }
            catch (Exception thrown)
            {
                thrownBySave = thrown;
                Refused(step, thrown);
            }
        }
        FileSystemInfo[] after = Entries(root, fileToWatch);
        if (after.Length == 0) Answer($"{step}/", Directory.Exists(root) ? "empty folder" : "no folder");
        HashSet<string?> filled = [.. after.Select(entry => Path.GetDirectoryName(entry.FullName))];
        foreach (FileSystemInfo entry in after)
        {
            string name = $"{step}/{(fileToWatch is null ? CallName().Replace(Relative(root, entry.FullName), ".one-call.tmp") : "file")}";
            if (entry is not FileInfo file)
            {
                if (!filled.Contains(entry.FullName)) Answer(name + "/", "empty folder");
                continue;
            }
            bool left = file.LastWriteTimeUtc == TimeOf(file.FullName);
            try
            {
                if (!left || !_known.ContainsKey(file.FullName)) _known[file.FullName] = Described(File.ReadAllBytes(file.FullName));
            }
            catch (Exception error) when (SaveRefusal.IsSystem(error) && _receipt.RecordUnreadableManifest && left &&
                file.FullName == TileWorldFile.ManifestPath(root) &&
                thrownBySave is TileWorldException { Reason: TileWorldRefusal.ManifestReadFailed })
            {
                before.Remove(file.FullName);
                Answer(name, "left unreadable");
                continue;
            }
            Answer(name, $"{(!before.Remove(file.FullName) ? "new" : left ? "left" : "written")} {_known[file.FullName]}");
        }
        foreach (string gone in before)
        {
            _known.Remove(gone);
            Answer($"{step}/{Relative(root, gone)}", "deleted");
        }
        ended?.Invoke(thrownBySave);
        return thrownBySave;
    }

    /// <summary>Records what a load says, and whether the loaded world saves to the same files.</summary>
    public void Load(string step, string folder = "world")
    {
        try
        {
            TileWorldDocument doc = TileWorldFile.Load(Folder(folder));
            string again = Folder($"again {_loads++}");
            RequireSaved(Watch($"{step}/saved again", again, () => TileWorldFile.Save(doc, again, force: true), saved: doc, force: true));
            Answer(step, $"loads {TileWorldHash.OfWorld(doc)}, saved again {Difference(Folder(folder), again)}");
        }
        catch (Exception thrown) { Refused(step, thrown); }
    }

    public void LoadPrefab(string step, string name = "prefab.json")
    {
        try
        {
            TilePrefab prefab = TilePrefabFile.Load(Path.Combine(Folder("prefabs"), name));
            SavePrefab($"{step}, saved again", prefab, "again-" + name);
        }
        catch (Exception thrown) { Refused(step, thrown); }
    }

    void Refused(string step, Exception thrown)
    {
        Answer(step, SaveRefusal.Describe(thrown, _root));
        if (SaveRefusal.IsSystem(thrown)) Answer($"{step}/{SaveReceipt.OwnSystem}", thrown.GetType().Name);
    }

    string Difference(string first, string second)
    {
        var left = Names(first);
        string[] other = [.. left.Union(Names(second)).Order(StringComparer.Ordinal).Where(name => Content(first, name) != Content(second, name))];
        return other.Length == 0 ? "the same" : "differs in " + string.Join(", ", other.Select(name => $"{name} ({Content(second, name)})"));
    }

    string Content(string root, string name)
    {
        string path = Path.Combine(root, name);
        return File.Exists(path) ? Described(File.ReadAllBytes(path)) : "no file";
    }

    /// <summary>The length and the hash of a file, as a row says them.</summary>
    public string Described(string path) => Described(File.ReadAllBytes(path));

    string Described(byte[] bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes.Length} {_receipt.Digest(bytes)}");

    DateTime TimeOf(string path) => _times.TryGetValue(path, out DateTime time) ? time : _times[path] = Old.AddSeconds(2 * _times.Count);

    string Rooted(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder(folder)));

    public static FileSystemInfo[] Entries(string root, string? file = null)
    {
        if (file is not null) return File.Exists(file) ? [new FileInfo(file)] : [];
        FileSystemInfo[] found = Directory.Exists(root) ? new DirectoryInfo(root).GetFileSystemInfos("*", SearchOption.AllDirectories) : [];
        foreach (FileSystemInfo entry in found) entry.Refresh(); // Windows lists the times of a folder's own table, which can lag.
        return found;
    }

    static string[] Names(string root) => [.. Entries(root).OfType<FileInfo>().Select(file => Relative(root, file.FullName)).Order(StringComparer.Ordinal)];

    static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    [GeneratedRegex(@"\.[0-9a-f]{32}\.tmp$", RegexOptions.CultureInvariant)]
    private static partial Regex CallName();
}
