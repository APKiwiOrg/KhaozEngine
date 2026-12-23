using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KhaozEngine.ShaderBuild;

/// <summary>The machine's stage entries, shared by every checkout. Each file is named by its key and dependency contents and never changes.</summary>
internal sealed class SharedStageStore(string root)
{
    public const string Variable = "KHAOZ_SHADER_STAGE_CACHE";
    internal const string PruneMarker = ".pruned";
    private const long MaxBytes = 1L << 30;
    private static readonly TimeSpan MaxUnused = TimeSpan.FromDays(14);
    private static readonly TimeSpan Upkeep = TimeSpan.FromDays(1);

    /// <summary>The folder KHAOZ_SHADER_STAGE_CACHE names, LocalApplicationData/khaozengine/shader-stages when unset, or null when off.</summary>
    public static string? DefaultRoot(Func<string, string?> environment)
    {
        var configured = environment(Variable)?.Trim();
        if (!string.IsNullOrEmpty(configured))
        {
            if (configured.ToLowerInvariant() is "off" or "0" or "false" or "no" or "none")
                return null;
            return Path.IsPathFullyQualified(configured)
                ? configured
                : throw new ShaderBuildException(ShaderBuildFailure.InvalidSharedCache,
                    $"{Variable} must be an absolute folder path or 'off'.", overrideVariable: Variable);
        }
        // The shader-stage-cache action restores each project's own entries, and a hosted runner's disk ends with the job.
        if (string.Equals(environment("CI"), "true", StringComparison.OrdinalIgnoreCase))
            return null;
        return SlangcResolver.MachineFolder("shader-stages");
    }

    public CachedStage? Read(string key, Func<byte[], CachedStage?> decode, out byte[]? entry)
    {
        foreach (var path in Candidates(key))
            try
            {
                entry = File.ReadAllBytes(path);
                if (decode(entry) is not { } stage)
                    continue;
                MarkUsed(path);
                return stage;
            }
            catch (Exception problem) when (IsUnavailable(problem))
            {
            }
        entry = null;
        return null;
    }

    public void Write(string key, string contents, byte[] entry)
    {
        try
        {
            AtomicFile.WriteReplacing(Path.Combine(Shard(key), $"{key}.{contents}{StageEntryFile.Extension}"), entry);
        }
        catch (Exception problem) when (IsUnavailable(problem))
        {
        }
    }

    /// <summary>Once a day, removes entries no build has used for two weeks, then the least recently used above 1 GiB.</summary>
    public void PruneWhenDue()
    {
        var marker = Path.Combine(root, PruneMarker);
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < Upkeep)
                return;
            Directory.CreateDirectory(root);
            using var pruning = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Prune(MaxUnused, MaxBytes);
            pruning.WriteByte(0);
        }
        catch (Exception problem) when (IsUnavailable(problem))
        {
        }
    }

    internal void Prune(TimeSpan maxUnused, long maxBytes)
    {
        var now = DateTime.UtcNow;
        var files = new DirectoryInfo(root).EnumerateDirectories("??")
            .SelectMany(shard => shard.EnumerateFiles()).ToArray();
        foreach (var temporary in files.Where(file => IsTemporary(file.Name) && now - file.LastWriteTimeUtc > Upkeep))
            Delete(temporary);
        long kept = 0;
        foreach (var entry in files.Where(file => IsEntry(file.Name)).OrderByDescending(file => file.LastWriteTimeUtc))
        {
            kept += entry.Length;
            if (now - entry.LastWriteTimeUtc > maxUnused || kept > maxBytes)
                Delete(entry);
        }
    }

    private static void MarkUsed(string path)
    {
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > Upkeep)
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception problem) when (IsUnavailable(problem))
        {
        }
    }

    private string[] Candidates(string key)
    {
        try
        {
            return Directory.GetFiles(Shard(key), $"{key}.*{StageEntryFile.Extension}");
        }
        catch (Exception problem) when (IsUnavailable(problem))
        {
            return [];
        }
    }

    private string Shard(string key) => Path.Combine(root, key[..2]);

    private static void Delete(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch (Exception problem) when (IsUnavailable(problem))
        {
        }
    }

    private static bool IsEntry(string name) => name.Split('.') is [var key, var contents, "stage"] && IsEntry(key, contents);

    private static bool IsTemporary(string name) =>
        name.Split('.') is ["", var key, var contents, "stage", var id, "tmp"]
        && IsEntry(key, contents) && Guid.TryParseExact(id, "N", out _);

    private static bool IsEntry(string key, string contents) =>
        key.Length == SlangStageCache.KeyLength && contents.Length == SlangStageCache.ContentsLength
        && key.All(Uri.IsHexDigit) && contents.All(Uri.IsHexDigit);

    private static bool IsUnavailable(Exception problem) => problem is IOException or UnauthorizedAccessException;
}
