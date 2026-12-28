using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileCatalogResolutionTests
{
    [NativeFact]
    public void CatalogReferencesFollowInternalLinksInManifestOrder()
    {
        using var fixture = World(["../alias.json", "local.json"]);
        string root = fixture.Directory;
        string world = Path.Combine(root, "world");
        string shared = Path.Combine(root, "shared.json");
        string local = Path.Combine(world, "local.json");
        File.WriteAllText(shared, "shared");
        File.WriteAllText(local, "local");
        File.CreateSymbolicLink(Path.Combine(root, "alias.json"), "shared.json");

        var paths = TileWorldFiles.ResolveCatalogs(world, root);

        Assert.Equal(["shared.json", "local.json"], paths.Select(Path.GetFileName));
        Assert.Equal(["shared", "local"], paths.Select(File.ReadAllText));
        Assert.All(paths, path => Assert.True(Path.IsPathFullyQualified(path)));
    }

    [NativeFact]
    public void CatalogResolutionReturnsPathsBeyondTheInitialBuffer()
    {
        string component = new('a', 180);
        string reference = string.Join("/", component, component, component, "catalog.json");
        using var fixture = World([reference]);
        string world = Path.Combine(fixture.Directory, "world");
        string directory = Directory.CreateDirectory(Path.Combine(world, component, component, component)).FullName;
        File.WriteAllText(Path.Combine(directory, "catalog.json"), "{}");

        string path = Assert.Single(TileWorldFiles.ResolveCatalogs(world, world));

        Assert.EndsWith("/" + reference, path.Replace('\\', '/'));
        Assert.Equal("{}", File.ReadAllText(path));
    }

    [NativeFact]
    public void AContentRootThatIsALinkResolvesByDirectoryIdentity()
    {
        using var fixture = World(["catalog.json"]);
        string world = Path.Combine(fixture.Directory, "world");
        string alias = Path.Combine(fixture.Directory, "alias");
        Directory.CreateSymbolicLink(alias, world);
        File.WriteAllText(Path.Combine(world, "catalog.json"), "{}");

        string path = Assert.Single(TileWorldFiles.ResolveCatalogs(world, alias));

        Assert.EndsWith("/world/catalog.json", path.Replace('\\', '/'));
        Assert.Equal("{}", File.ReadAllText(path));
    }

    [NativeFact]
    public void CatalogLinkCannotCrossTheContentRoot()
    {
        using var fixture = World(["link.json"]);
        string world = Path.Combine(fixture.Directory, "world");
        string outside = Path.Combine(fixture.Directory, "outside.json");
        File.WriteAllText(outside, "{}");
        File.CreateSymbolicLink(Path.Combine(world, "link.json"), outside);

        var error = Assert.Throws<TileWorldException>(() => TileWorldFiles.ResolveCatalogs(world, world));

        Assert.Equal(TileWorldRefusal.WorldFilePathUnsafe, error.Reason);
        Assert.Equal(("link.json", "contentRoot"), (error.SourceName, error.Field));
    }

    [NativeTheory]
    [InlineData("/catalog.json")]
    [InlineData(@"C:\catalog.json")]
    [InlineData("../missing.json")]
    [InlineData(null)]
    public void CatalogReferencesRejectRootedNullAndEscapingEntries(string? reference)
    {
        using var fixture = World([reference]);
        string world = Path.Combine(fixture.Directory, "world");
        File.WriteAllText(Path.Combine(world, "catalog.json"), "{}");

        var error = Assert.Throws<TileWorldException>(() => TileWorldFiles.ResolveCatalogs(world, world));

        Assert.Equal(TileWorldRefusal.WorldFilePathUnsafe, error.Reason);
        Assert.Equal((reference ?? string.Empty, "contentRoot"), (error.SourceName, error.Field));
    }

    [NativeFact]
    public void CatalogResolutionBoundsTheListBeforeWalkingAnyPath()
    {
        using var fixture = World(Enumerable.Repeat("missing.json", 4097).ToArray());
        string world = Path.Combine(fixture.Directory, "world");

        var error = Assert.Throws<TileWorldException>(() => TileWorldFiles.ResolveCatalogs(world, world));

        Assert.Equal(TileWorldRefusal.WorldFileLimitExceeded, error.Reason);
        Assert.Equal("catalogPaths", error.Field);
        Assert.Equal(4097L, error.Actual);
        Assert.Equal(4096L, error.Limit);
    }

    private static TileFormatParityTests.ManifestFile World(string?[] references)
    {
        var fixture = new TileFormatParityTests.ManifestFile("{}"u8.ToArray());
        string world = Path.Combine(fixture.Directory, "world");
        Directory.CreateDirectory(world);
        File.WriteAllBytes(Path.Combine(world, "world.json"), JsonSerializer.SerializeToUtf8Bytes(
            new { formatVersion = 1, id = "world", catalogPaths = references }));
        return fixture;
    }
}
