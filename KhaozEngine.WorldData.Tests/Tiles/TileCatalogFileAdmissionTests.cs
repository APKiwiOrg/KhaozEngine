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
