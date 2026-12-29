using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace KhaozEngine.ShaderBuild;

/// <summary>Answers a stage from the project's own entries, then from the machine's shared ones, and records each fresh compile in both.</summary>
internal sealed class SlangStageCache : IDisposable
{
    public const int KeyLength = SHA256.HashSizeInBytes * 2;
    public const int ContentsLength = 32;
    private const int FormatVersion = 2;
    private readonly ProjectStageStore? _project;
    private readonly SharedStageStore? _shared;
    private readonly StagedSlangSources _sources;
    private readonly string _canonicalSourceRoot;
    private readonly string _context;
    private readonly ConcurrentDictionary<string, string> _dependencyHashes = new(StringComparer.Ordinal);
    private int _projectHits;
    private int _sharedHits;

    private SlangStageCache(ProjectStageStore? project, SharedStageStore? shared,
        StagedSlangSources sources, string slangcVersion, string archiveSha256)
    {
        _project = project;
        _shared = shared;
        _sources = sources;
        _canonicalSourceRoot = StagedSlangSources.CanonicalDirectory(new DirectoryInfo(sources.Root));
        _context = Hash(new CacheContext(
            FormatVersion, ToolSources, slangcVersion, archiveSha256,
            RuntimeInformation.RuntimeIdentifier, sources.RelativePaths.Order(StringComparer.Ordinal).ToArray()));
    }

    /// <summary>Relative path and SHA-256 of each source this tool was compiled from, recorded by its build.</summary>
    public static string[] ToolSources { get; } = [.. typeof(SlangStageCache).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(entry => entry.Key == "KhaozToolSources")
        .Value!.Split('|').Order(StringComparer.Ordinal)];

    public int ProjectHits => _projectHits;
    public int SharedHits => _sharedHits;

    public static SlangStageCache? Open(
        string? projectDirectory, string? sharedRoot, StagedSlangSources sources, string slangcVersion, ResolvedSlangc slangc)
    {
        if (slangc.ArchiveSha256 is not { } archiveSha256)
            return null;
        var project = projectDirectory is null ? null : ProjectStageStore.TryOpen(projectDirectory);
        var shared = sharedRoot is null ? null : new SharedStageStore(sharedRoot);
        if (project is null && shared is null)
            return null;
        try
        {
            return new SlangStageCache(project, shared, sources, slangcVersion, archiveSha256);
        }
        catch
        {
            project?.Dispose();
            throw;
        }
    }

    public string Key(IEnumerable<string> arguments, bool validated) =>
        Hash(new StageKey(_context, validated, arguments.Select(argument => argument == _sources.Root ? "." : argument).ToArray()));

    public CachedStage? Read(string key)
    {
        if (_project?.Read(key, Decode) is { } own)
        {
            Interlocked.Increment(ref _projectHits);
            return own;
        }
        byte[]? entry = null;
        if (_shared?.Read(key, Decode, out entry) is not { } stage)
            return null;
        _project?.Write(key, entry!);
        Interlocked.Increment(ref _sharedHits);
        return stage;

        CachedStage? Decode(byte[] bytes) => StageEntryFile.Decode(bytes, key,
            (path, hash) => _sources.Contains(path) && DependencyHash(path) == hash);
    }

    public void Write(string key, string source, string depfile, SlangOutput output, string relativeDiagnostics)
    {
        var dependencies = ReadDependencies(source, depfile);
        if (dependencies is null)
            return;
        var entry = StageEntryFile.Encode(new CachedStage(key, dependencies, output.Code, output.Reflection, relativeDiagnostics));
        _project?.Write(key, entry);
        _shared?.Write(key, Hash(dependencies)[..ContentsLength], entry);
    }

    public void Prune()
    {
        _project?.Prune();
        _shared?.PruneWhenDue();
    }

    public void Dispose() => _project?.Dispose();

    private SortedDictionary<string, string>? ReadDependencies(string source, string depfile)
    {
        var paths = SlangDepfile.Read(depfile);
        if (paths is null)
            return null;
        var dependencies = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var relative = _sources.RelativeDependencyPath(path, _canonicalSourceRoot);
            if (relative is null) return null;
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

    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private sealed record CacheContext(
        int Format, string[] Tool, string SlangVersion, string ArchiveSha256, string Host, string[] Sources);
    private sealed record StageKey(string Context, bool Validated, string[] Arguments);
}
