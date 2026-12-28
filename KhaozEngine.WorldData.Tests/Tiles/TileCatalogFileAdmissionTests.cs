using System;
using System.IO;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileCatalogFileAdmissionTests
{
    [NativeFact]
    public void CatalogSyntaxAndSourceAreReportedBeforeOpeningAnotherFile()
    {
        using var fixture = new TileFormatParityTests.ManifestFile(
            "{\n  \"materials\":[],\n  \"archetypes\":[@]\n}"u8.ToArray());
        string valid = Path.Combine(fixture.Directory, "first.json");
        File.WriteAllText(valid, "{}");
        string missing = Path.Combine(fixture.Directory, "missing.json");

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([valid, fixture.Path, missing]));

        Assert.Equal(TileWorldRefusal.CatalogJsonMalformed, error.Reason);
        Assert.Equal(fixture.Path, error.SourceName);
        var json = Assert.IsType<JsonException>(error.InnerException);
        Assert.Equal((2L, 16L), (json.LineNumber, json.BytePositionInLine));
    }

    [NativeFact]
    public void CatalogDtoConversionKeepsTheManagedReaderLocation()
    {
        const string source = """{"materials":[{"id":1.0,"name":"grass","color":"#112233"}]}""";
        using var fixture = new TileFormatParityTests.ManifestFile(Encoding.UTF8.GetBytes(source));
        var legacy = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(source, fixture.Path));
        var expected = Assert.IsAssignableFrom<JsonException>(legacy.InnerException);

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([fixture.Path]));

        Assert.Equal(TileWorldRefusal.CatalogJsonMalformed, error.Reason);
        Assert.Equal((fixture.Path, "$.materials[0].id"), (error.SourceName, error.Field));
        var json = Assert.IsAssignableFrom<JsonException>(error.InnerException);
        Assert.Equal((expected.Path, expected.LineNumber, expected.BytePositionInLine),
            (json.Path, json.LineNumber, json.BytePositionInLine));
    }

    [NativeFact]
    public void InvalidCatalogStringKeepsTheLegacyCauseInsideTheFileRefusal()
    {
        const string source = """{"materials":[{"id":1,"name":"\ud800","color":"#112233"}]}""";
        using var fixture = new TileFormatParityTests.ManifestFile(Encoding.UTF8.GetBytes(source));
        Assert.Throws<InvalidOperationException>(() => TileWorldCatalogs.LoadJson(source, fixture.Path));

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([fixture.Path]));

        Assert.Equal((TileWorldRefusal.CatalogJsonMalformed, fixture.Path), (error.Reason, error.SourceName));
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [NativeFact]
    public void CatalogReadPreservesPermissionDeniedOnUnix()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var fixture = new TileFormatParityTests.ManifestFile("{}"u8.ToArray());
        File.SetUnixFileMode(fixture.Path, UnixFileMode.None);

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([fixture.Path]));

        Assert.Equal((TileWorldRefusal.CatalogReadFailed, fixture.Path), (error.Reason, error.SourceName));
        Assert.IsType<UnauthorizedAccessException>(error.InnerException);
    }

    [NativeFact]
    public void CatalogSchemaFindingsPrecedeDuplicateMaterialIds()
    {
        using var fixture = new TileFormatParityTests.ManifestFile("""
            {"materials":[{"id":1,"name":"one","color":"#112233"},{"id":1,"name":"two","color":"#112233"}],
             "archetypes":[{"id":"rock","name":"rock","meshRef":false,"sizeX":0}]}
            """u8.ToArray());

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([fixture.Path]));

        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, error.Reason);
        Assert.Equal(new[] { "/archetypes/0/meshRef", "/archetypes/0/sizeX" }, error.SchemaFields);
    }

    [NativeFact]
    public void CatalogReadUsesTextDecodingAndOneCallerSourceForEveryRow()
    {
        var encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        const string json = """
            {"materials":[{"id":7,"name":"pā","color":"#112233"}],
             "archetypes":[{"id":"stone","name":"Kōhatu","meshRef":"stone.glb"}]}
            """;
        using var fixture = new TileFormatParityTests.ManifestFile([.. encoding.GetPreamble(), .. encoding.GetBytes(json)]);
        string relativePath = Path.GetRelativePath(Environment.CurrentDirectory, fixture.Path);

        var catalog = TileWorldCatalogs.Load([relativePath]);

        Assert.Same(relativePath, catalog.MaterialSource(7));
        Assert.Same(relativePath, catalog.ArchetypeSource("stone"));
        Assert.Equal("Kōhatu", catalog.Archetype("stone")!.Name);
    }
}
