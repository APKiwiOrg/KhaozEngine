using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using KhaozEngine.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

[CollectionDefinition(nameof(MapFolderSourceTests), DisableParallelization = true)]
public sealed class MapFolderSourceCollection;

[Collection(nameof(MapFolderSourceTests))]
public sealed class MapFolderSourceTests
{
    [Fact]
    public void FolderRootCasesMatchTheNativeFixture()
    {
        var expected = File.ReadLines(MapPageTrace.Fixture("storage-roots.tsv"))
            .Select(line => line.Split('\t'))
            .ToDictionary(fields => fields[0], fields => fields[1], StringComparer.Ordinal);
        string folder = Directory.CreateTempSubdirectory("map-root-").FullName;
        string previous = Directory.GetCurrentDirectory();
        try
        {
            string root = Path.Combine(folder, "map");
            string digest = Convert.ToHexStringLower(SHA256.HashData("abc"u8));
            string payload = MapSurfaceStorageLayout.PathOf(root, 'd', digest);
            Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
            File.WriteAllText(payload, "abc");

            string Status(string input)
            {
                try
                {
                    byte[] bytes = MapSurfaceStorageLayout.Read(Path.GetFullPath(input), 'd', digest);
                    return bytes.AsSpan().SequenceEqual("abc"u8) ? "Present" : "Corrupt";
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return "Missing"; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return "Corrupt"; }
            }
            void Check(string name, string input) => Assert.Equal(expected[name], Status(input));

            Check("missing-root", Path.Combine(folder, "missing"));
            Check("empty-root", "");
            Check("missing-parent", Path.Combine(folder, "missing", "..", "map"));
            Directory.SetCurrentDirectory(folder);
            string captured = Path.GetFullPath("map");
            Directory.SetCurrentDirectory(Path.Combine(root, "tiles"));
            Assert.Equal(expected["relative-after-chdir"], Status(captured));
            Directory.SetCurrentDirectory(previous);

            if (OperatingSystem.IsWindows())
            {
                Check("ordinary-drive", root);
                Check("trailing-dots", root + "...");
                Check("trailing-spaces", root + "   ");
                Check("extended-slash", @"\\?\" + folder + "/map");
                Check("extended-dotdot", @"\\?\" + Path.Combine(folder, "missing", "..", "map"));
                if (root.Length > 2 && root[1] == ':')
                {
                    string share = @"\\localhost\" + root[0] + "$" + root[2..];
                    if (File.Exists(MapSurfaceStorageLayout.PathOf(share, 'd', digest)))
                        Check("unc-share", share);
                }
            }
            else
            {
                string leaf = Path.Combine(folder, "other", "leaf");
                Directory.CreateDirectory(leaf);
                Directory.CreateSymbolicLink(Path.Combine(folder, "link"), leaf);
                Check("symlink-parent", Path.Combine(folder, "link", "..", "map"));
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Directory.Delete(folder, recursive: true);
        }
    }
}
