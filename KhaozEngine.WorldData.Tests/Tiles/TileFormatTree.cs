using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

internal sealed record TileFormatFile(string Path, byte[] Bytes)
{
    public int Length => Bytes.Length;
    public string Sha256 { get; } = TileOracleRunner.Hash(Bytes);
}

internal sealed record TileFormatTree(string Root, TileFormatFile[] Files)
{
    internal static string Relative(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        if (!Inside(relative))
            throw new InvalidDataException("The file is outside the corpus.");
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static bool Inside(string relative) =>
        !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar,
            StringComparison.Ordinal);

    internal static IEnumerable<string> FilesUnder(string root)
    {
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Corpus links are not supported.");
            if (entry is DirectoryInfo directory)
            {
                foreach (string path in FilesUnder(directory.FullName)) yield return path;
            }
            else yield return entry.FullName;
        }
    }

    internal static string Fresh(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("A new output directory is required.");
        return Directory.CreateDirectory(path).FullName;
    }

    internal static (string Input, string Output) Roots(string input, string output)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        if (!Path.IsPathFullyQualified(input) || !Path.IsPathFullyQualified(output))
            throw new ArgumentException("Corpus paths must be absolute.");
        string source = Physical(new DirectoryInfo(input));
        string target = Physical(new DirectoryInfo(output));
        if (Inside(Path.GetRelativePath(source, target)) || Inside(Path.GetRelativePath(target, source)))
            throw new ArgumentException("The two trees must be disjoint.");
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException();
        return (source, Fresh(target));

        static string Physical(DirectoryInfo path)
        {
            if (path.Parent is null) return path.FullName;
            var entry = new DirectoryInfo(Path.Combine(Physical(path.Parent), path.Name));
            return entry.LinkTarget is null ? entry.FullName :
                Physical((DirectoryInfo)entry.ResolveLinkTarget(returnFinalTarget: true)!);
        }
    }

    internal static TileFormatTree Capture(string root, bool worldOnly = false)
    {
        string[] names = FilesUnder(root).Select(file => Relative(root, file))
            .Where(name => name != ".tileworld-save.lock")
            .Where(name => !worldOnly || name == "world.json" || name.StartsWith("regions/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Contains("world.json", names);
        return new(root, names.Select(name => new TileFormatFile(name, File.ReadAllBytes(Path.Combine(root, name)))).ToArray());
    }

    internal TileFormatFile FileAt(string path) => Assert.Single(Files, entry => entry.Path == path);

    internal string Seed(string path)
    {
        string root = Fresh(path);
        foreach (var file in Files)
        {
            string target = Path.Combine(root, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, file.Bytes);
        }
        return root;
    }

    internal void AssertSame(TileFormatTree other)
    {
        Assert.NotEqual(Path.GetFullPath(Root), Path.GetFullPath(other.Root));
        Assert.Equal(Files.Select(f => f.Path), other.Files.Select(f => f.Path));
        foreach (var (a, b) in Files.Zip(other.Files))
        {
            Assert.Equal(a.Length, b.Length);
            Assert.Equal(a.Sha256, b.Sha256);
            Assert.Equal(a.Bytes, b.Bytes);
        }
    }
}

internal sealed record TileFormatIdentity(string World, string Catalogs, string Combined);

internal sealed record TileFormatIdentities(TileFormatIdentity Managed, TileFormatIdentity Original, TileFormatIdentity Live)
{
    internal void AssertMatches(TileFormatIdentity expected)
    {
        Assert.Equal(expected, Managed);
        Assert.Equal(expected, Original);
        Assert.Equal(expected, Live);
    }
}

internal sealed record TileFormatFinding(string Code, RegionCoord? Region, TileCoord? Tile);

internal sealed record TileFormatWorld(string Path, int SourceVersion, TileFormatFile[] Input, TileFormatFile[] CatalogFiles,
    TileManifestRows Header, TileRegionRows[] Regions, TileCatalogRows Catalog, TileFormatFinding[] Validation,
    TileFormatIdentities Unloaded, TileFormatIdentities FirstResident, TileFormatIdentities AllResident,
    TileFormatFile[] Forced, TileFormatFile[] DirtyOnly)
{
    public TileFormatIdentity Identity => AllResident.Managed;
}

internal sealed record TileFormatReceipt(TileFormatWorld[] Worlds);
