using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;

namespace KhaozEngine.ShaderBuild;

/// <summary>One project's stage entries in its intermediate folder, owned by one build at a time and pruned to what that build used.</summary>
internal sealed class ProjectStageStore : IDisposable
{
    private readonly string _directory;
    private readonly FileStream _ownership;
    // Windows can refuse a rename while another variant has the destination entry open.
    // https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew
    private readonly object _entryFiles = new();
    private readonly ConcurrentDictionary<string, byte> _used = new(StringComparer.Ordinal);

    private ProjectStageStore(string directory, FileStream ownership)
    {
        _directory = directory;
        _ownership = ownership;
    }

    /// <summary>Returns null while another build owns the folder, because its owner publishes and prunes entries.</summary>
    public static ProjectStageStore? TryOpen(string directory)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        try
        {
            return new ProjectStageStore(directory, new FileStream(Path.Combine(directory, ".stage-cache.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public CachedStage? Read(string key, Func<byte[], CachedStage?> decode)
    {
        var path = EntryPath(key);
        if (!File.Exists(path))
            return null;
        try
        {
            byte[] bytes;
            lock (_entryFiles)
                bytes = File.ReadAllBytes(path);
            var stage = decode(bytes);
            if (stage is not null)
                _used.TryAdd(path, 0);
            return stage;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(string key, byte[] entry)
    {
        var path = EntryPath(key);
        lock (_entryFiles)
            AtomicFile.WriteReplacing(path, entry);
        _used.TryAdd(path, 0);
    }

    public void Prune()
    {
        foreach (var path in Directory.EnumerateFiles(_directory, "*" + StageEntryFile.Extension))
            if (IsKey(Path.GetFileNameWithoutExtension(path)) && !_used.ContainsKey(path))
                File.Delete(path);
        foreach (var temporary in Directory.EnumerateFiles(_directory, ".*" + StageEntryFile.Extension + ".*.tmp"))
            if (Path.GetFileName(temporary).Split('.') is ["", var key, "stage", var id, "tmp"]
                && IsKey(key) && Guid.TryParseExact(id, "N", out _))
                File.Delete(temporary);
    }

    public void Dispose() => _ownership.Dispose();

    private string EntryPath(string key) => Path.Combine(_directory, key + StageEntryFile.Extension);

    private static bool IsKey(string name) => name.Length == SlangStageCache.KeyLength && name.All(Uri.IsHexDigit);
}
