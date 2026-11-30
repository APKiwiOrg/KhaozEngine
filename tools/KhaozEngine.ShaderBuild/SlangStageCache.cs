using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal sealed class SlangStageCache : IDisposable
{
    private const int FormatVersion = 1;
    private const string EntryExtension = ".stage";
    private readonly string _directory;
    private readonly StagedSlangSources _sources;
    private readonly string _canonicalSourceRoot;
    private readonly string _context;
    private readonly FileStream _ownership;
    // Windows can refuse a rename while another variant has the destination entry open.
    // https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew
    private readonly object _entryFiles = new();
    private readonly ConcurrentDictionary<string, string> _dependencyHashes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _used = new(StringComparer.Ordinal);

    private SlangStageCache(
        string directory, StagedSlangSources sources, string slangcVersion, string slangc, string archiveSha256, FileStream ownership)
    {
        _directory = directory;
        _sources = sources;
        _canonicalSourceRoot = CanonicalDirectory(new DirectoryInfo(sources.Root));
        _context = Hash(JsonSerializer.SerializeToUtf8Bytes(new CacheContext(
            FormatVersion, typeof(SlangStageCache).Module.ModuleVersionId, slangcVersion, slangc, archiveSha256,
            RuntimeInformation.RuntimeIdentifier, sources.OriginalRoot, sources.RelativePaths.Order(StringComparer.Ordinal).ToArray())));
        _ownership = ownership;
    }

    public static SlangStageCache? Open(string? directory, StagedSlangSources sources, string slangcVersion, ResolvedSlangc slangc)
    {
        if (directory is null || slangc.ArchiveSha256 is not { } archiveSha256)
            return null;
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        FileStream ownership;
        try
        {
            ownership = new FileStream(Path.Combine(directory, ".stage-cache.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // Another process can skip the cache while its owner publishes and prunes entries.
            return null;
        }
        try
        {
            return new SlangStageCache(directory, sources, slangcVersion, slangc.Executable, archiveSha256, ownership);
        }
        catch
        {
            ownership.Dispose();
            throw;
        }
    }

    public string Key(IEnumerable<string> arguments, bool validated) =>
        Hash(JsonSerializer.SerializeToUtf8Bytes(new StageKey(_context, validated,
            arguments.Select(argument => argument == _sources.Root ? "." : argument).ToArray())));

    public CachedStage? Read(string key)
    {
        var path = EntryPath(key);
        if (!File.Exists(path))
            return null;
        try
        {
            byte[] bytes;
            lock (_entryFiles)
                bytes = File.ReadAllBytes(path);
            if (bytes.Length <= SHA256.HashSizeInBytes)
                return null;
            var payload = bytes.AsSpan(SHA256.HashSizeInBytes);
            if (!bytes.AsSpan(0, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(payload)))
                return null;
            var entry = JsonSerializer.Deserialize<CachedStage>(payload);
            if (entry is null || entry.Key != key || entry.Code is not { Length: > 0 }
                || string.IsNullOrEmpty(entry.Reflection) || entry.Diagnostics is null
                || entry.Dependencies is not { Count: > 0 }
                || entry.Dependencies.Any(dependency =>
                    !_sources.Contains(dependency.Key) || DependencyHash(dependency.Key) != dependency.Value))
                return null;
            _used.TryAdd(path, 0);
            return entry;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Write(string key, string source, string depfile, SlangOutput output, string diagnostics)
    {
        var dependencies = ReadDependencies(source, depfile);
        if (dependencies is null)
            return;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new CachedStage(key, dependencies, output.Code, output.Reflection, diagnostics));
        var bytes = new byte[SHA256.HashSizeInBytes + payload.Length];
        SHA256.HashData(payload, bytes);
        payload.CopyTo(bytes.AsSpan(SHA256.HashSizeInBytes));
        var path = EntryPath(key);
        lock (_entryFiles)
            AtomicFile.WriteReplacing(path, bytes);
        _used.TryAdd(path, 0);
    }

    public void Prune()
    {
        foreach (var path in Directory.EnumerateFiles(_directory, "*" + EntryExtension))
            if (IsKey(Path.GetFileNameWithoutExtension(path)) && !_used.ContainsKey(path))
                File.Delete(path);
        foreach (var temporary in Directory.EnumerateFiles(_directory, ".*" + EntryExtension + ".*.tmp"))
            if (Path.GetFileName(temporary).Split('.') is ["", var key, "stage", var id, "tmp"]
                && IsKey(key) && Guid.TryParseExact(id, "N", out _))
                File.Delete(temporary);
    }

    public void Dispose() => _ownership.Dispose();

    private Dictionary<string, string>? ReadDependencies(string source, string depfile)
    {
        var paths = SlangDepfile.Read(depfile);
        if (paths is null)
            return null;
        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var fullPath = Path.GetFullPath(path, _sources.Root);
            var relative = Path.GetRelativePath(_sources.Root, fullPath);
            if (!_sources.Contains(relative))
                relative = Path.GetRelativePath(_canonicalSourceRoot, fullPath);
            if (!_sources.Contains(relative))
                return null;
            dependencies[relative] = DependencyHash(relative);
        }
        var sourceRelative = Path.GetRelativePath(_sources.Root, Path.GetFullPath(source, _sources.Root));
        return dependencies.ContainsKey(sourceRelative) ? dependencies : null;
    }

    private string DependencyHash(string relative) => _dependencyHashes.GetOrAdd(relative, path =>
    {
        using var file = File.OpenRead(Path.Combine(_sources.Root, path));
        return Convert.ToHexString(SHA256.HashData(file));
    });

    private string EntryPath(string key) => Path.Combine(_directory, key + EntryExtension);

    private static bool IsKey(string key) => key.Length == SHA256.HashSizeInBytes * 2 && key.All(Uri.IsHexDigit);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // slangc writes canonical paths, including the target of a symlinked temporary directory.
    private static string CanonicalDirectory(DirectoryInfo directory)
    {
        if (directory.Parent is not { } parent)
            return directory.FullName;
        var path = Path.Combine(CanonicalDirectory(parent), directory.Name);
        return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
    }

    private sealed record CacheContext(
        int Format, Guid Tool, string SlangVersion, string Slangc, string ArchiveSha256, string Host, string Root, string[] Sources);
    private sealed record StageKey(string Context, bool Validated, string[] Arguments);
}

internal sealed record CachedStage(
    string Key, Dictionary<string, string> Dependencies, byte[] Code, string Reflection, string Diagnostics);
