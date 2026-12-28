using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileWorldReadOnlyTests
{
    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_placement_at_an_unrepresentable_region_edge_keeps_the_decoding_cause(bool streamed)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var edge = new RegionCoord(int.MaxValue / TileRegion.Size, 0);
        byte[] region = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            edge.Rx,
            edge.Rz,
            planes = new object?[] { null },
            objects = new[] { new { id = 1, x = edge.OriginX, z = 0, plane = 0 } },
        }, TileWorldJson.Region));
        string path = WriteRegion(fixture, edge, region, TileWorldHash.OfRegionBytes(region));

        var error = Assert.Throws<TileWorldException>(() =>
        {
            if (streamed) TileWorldSource.Open(fixture.Directory).EnsureLoaded(edge);
            else TileWorldFile.Load(fixture.Directory);
        });

        Assert.Equal((TileWorldRefusal.RegionJsonMalformed, path, edge), (error.Reason, error.SourceName, error.Region));
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Equal(region, TileWorldFiles.Open(fixture.Directory).ReadRegionFile(edge));
    }

    [NativeFact]
    public void A_region_hash_refusal_bounds_and_escapes_the_message_while_keeping_the_hash()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string expected = "\u001b\n" + new string('x', 1_000);
        string path = WriteRegion(fixture, default, """{"rx":0,"rz":0,"planes":[null]}"""u8.ToArray(), expected);

        var error = Assert.Throws<TileWorldException>(() => TileWorldFile.Load(fixture.Directory));

        Assert.Equal(TileWorldRefusal.RegionHashMismatch, error.Reason);
        Assert.Equal(path, error.SourceName);
        Assert.Equal(expected, error.ExpectedHash);
        Assert.DoesNotContain("\u001b", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 201), error.Message, StringComparison.Ordinal);
    }

    [NativeFact]
    public void A_refused_read_does_not_cut_a_long_path_or_its_cause()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string path = Path.Combine(fixture.Directory, new string('d', 120), new string('e', 120), "catalog.json");

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([path]));

        Assert.Equal(TileWorldRefusal.CatalogReadFailed, error.Reason);
        Assert.Equal(path, error.SourceName);
        Assert.IsType<DirectoryNotFoundException>(error.InnerException);
        Assert.DoesNotContain("…", error.Message, StringComparison.Ordinal);
    }

    private static string WriteRegion(TileFormatParityTests.ManifestFile fixture, RegionCoord coord, byte[] bytes, string hash)
    {
        string path = TileWorldFile.RegionPath(fixture.Directory, coord);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.WriteAllText(fixture.Path, JsonSerializer.Serialize(new TileWorldManifest
        {
            Id = "region",
            FormatVersion = 1,
            PlaneCount = 1,
            Regions = [new() { Rx = coord.Rx, Rz = coord.Rz, Hash = hash }],
        }, TileWorldJson.Manifest));
        return path;
    }

    [NativeFact]
    public void AllReadPathsUseStagedBytesWithoutWritingToTheWorld()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        TileWorldStreamingTests.MakeWorld(fixture.Directory, "read-only");
        var raw = TileWorldFiles.Open(fixture.Directory);
        var row = Assert.Single(raw.Regions);
        string normal = TileWorldFile.RegionPath(fixture.Directory, row.Region);
        byte[] authored = File.ReadAllBytes(normal);
        var initial = raw.ReadRegionFile(row.Region);
        Assert.Equal(authored, initial);
        Assert.False(raw.UsedStagedRegion);
        string hash = Assert.IsType<string>(row.Hash);
        File.Copy(normal, $"{normal}.{hash.ToLowerInvariant()}.new");
        File.WriteAllText(normal, "wrong bytes");

        WithReadOnlyPermissions(fixture.Directory, () =>
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.Open(
                Path.Combine(fixture.Directory, "create-control"), FileMode.CreateNew, FileAccess.Write).Dispose());
            Assert.Throws<UnauthorizedAccessException>(() => File.Open(normal, FileMode.Open, FileAccess.Write).Dispose());
            var before = Snapshot(fixture.Directory);

            var world = TileWorldFile.Load(fixture.Directory);
            Assert.Equal(7, world.GetUnderlay(1, 1, 0));
            Assert.True(world.Source!.UsedStagedRegion);
            var source = TileWorldSource.Open(fixture.Directory);
            Assert.False(source.UsedStagedRegion);
            var loaded = Assert.IsType<TileRegion>(source.EnsureLoaded(row.Region));
            Assert.True(source.UsedStagedRegion);
            Assert.True(source.Unload(row.Region));
            Assert.True(source.UsedStagedRegion);
            Assert.NotSame(loaded, Assert.IsType<TileRegion>(source.EnsureLoaded(row.Region)));
            Assert.Equal(7, source.Document.GetUnderlay(1, 1, 0));

            var bytes = Assert.IsType<byte[]>(raw.ReadRegionFile(row.Region));
            Assert.True(raw.UsedStagedRegion);
            Assert.Equal(authored, bytes);
            bytes[0] ^= 1;
            Assert.Equal(authored, raw.ReadRegionFile(row.Region));
            Assert.Equal(before, Snapshot(fixture.Directory));
        });

        File.WriteAllBytes(normal, authored);
        Assert.Equal(authored, raw.ReadRegionFile(row.Region));
        Assert.True(raw.UsedStagedRegion);
    }

    private static (string Path, string? Link, DateTime Modified, long? Size, string? Digest)[] Snapshot(string world) =>
        new DirectoryInfo(world).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .Prepend(new DirectoryInfo(world)).OrderBy(entry => entry.FullName, StringComparer.Ordinal)
            .Select(entry =>
            {
                var file = entry as FileInfo;
                string? digest = file is null ? null : Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file.FullName)));
                return (entry.FullName, entry.LinkTarget, entry.LastWriteTimeUtc, file?.Length, digest);
            }).ToArray();

    internal static void WithReadOnlyPermissions(string world, Action read)
    {
        if (OperatingSystem.IsWindows())
        {
            WithDeniedWindowsWrites(new DirectoryInfo(world), read);
            return;
        }

        var modes = new Dictionary<string, UnixFileMode>();
        try
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(world, "*", SearchOption.AllDirectories).Prepend(world))
            {
                UnixFileMode old = File.GetUnixFileMode(path);
                modes.Add(path, old);
                File.SetUnixFileMode(path, old & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
            }
            read();
        }
        finally
        {
            foreach (var (path, mode) in modes) File.SetUnixFileMode(path, mode);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WithDeniedWindowsWrites(DirectoryInfo world, Action read)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var original = world.GetAccessControl(AccessControlSections.Access);
        var denied = world.GetAccessControl(AccessControlSections.Access);
        denied.AddAccessRule(new FileSystemAccessRule(identity.User!,
            FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny));
        world.SetAccessControl(denied);
        try { read(); }
        finally
        {
            denied.SetSecurityDescriptorBinaryForm(original.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            world.SetAccessControl(denied);
        }
    }
}
