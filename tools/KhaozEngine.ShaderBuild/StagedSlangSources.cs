using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.ShaderBuild;

internal sealed class StagedSlangSources
{
    private readonly Dictionary<string, string> _originals = new(StringComparer.Ordinal);

    public string OriginalRoot { get; }
    public string Root { get; }
    public IEnumerable<string> RelativePaths => _originals.Keys;

    public StagedSlangSources(string manifestFolder, string workFolder)
    {
        OriginalRoot = Path.GetFullPath(manifestFolder);
        Root = Path.GetFullPath(Path.Combine(workFolder, "src"));
        Directory.CreateDirectory(Root);
        foreach (var original in Directory.EnumerateFiles(OriginalRoot, "*.slang", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(OriginalRoot, original);
            var staged = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
            File.WriteAllBytes(staged, WithoutCarriageReturns(File.ReadAllBytes(original)));
            _originals.Add(relative, original);
        }
    }

    public bool Contains(string relativePath) => _originals.ContainsKey(relativePath);

    internal string? RelativeDependencyPath(string path, string canonicalRoot)
    {
        var fullPath = Path.GetFullPath(path, Root);
        var relative = Path.GetRelativePath(Root, fullPath);
        if (!Contains(relative))
            relative = Path.GetRelativePath(canonicalRoot, fullPath);
        return Contains(relative) ? relative : null;
    }

    // slangc writes canonical paths, including the target of a symlinked temporary directory.
    internal static string CanonicalDirectory(DirectoryInfo directory)
    {
        if (directory.Parent is not { } parent) return directory.FullName;
        var path = Path.Combine(CanonicalDirectory(parent), directory.Name);
        return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
    }

    public string MapDiagnostics(string diagnostics)
    {
        var lines = diagnostics.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            foreach (var (relative, original) in _originals)
            {
                var staged = Path.Combine(Root, relative);
                if (lines[i].StartsWith(staged + "(", StringComparison.Ordinal)
                    || lines[i].StartsWith(staged.Replace('\\', '/') + "(", StringComparison.Ordinal))
                    lines[i] = original + lines[i][staged.Length..];
                else if (lines[i].StartsWith(relative + "(", StringComparison.Ordinal)
                    || lines[i].StartsWith(relative.Replace('\\', '/') + "(", StringComparison.Ordinal))
                    lines[i] = original + lines[i][relative.Length..];
            }
        return string.Join('\n', lines);
    }

    private static byte[] WithoutCarriageReturns(byte[] bytes)
    {
        var kept = new List<byte>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
            if (bytes[i] != (byte)'\r' || i + 1 >= bytes.Length || bytes[i + 1] != (byte)'\n')
                kept.Add(bytes[i]);
        return kept.ToArray();
    }
}
