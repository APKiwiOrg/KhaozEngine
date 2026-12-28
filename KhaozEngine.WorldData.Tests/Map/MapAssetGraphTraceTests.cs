using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapAssetGraphTraceTests
{
    static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Public_scenes_supply_ordinal_reads_and_verified_closures()
    {
        var rows = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled" })
        {
            string folder = Path.Combine(Fixtures, "maps", scene);
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,
                form == "whole" ? "whole.json" : Path.Combine("tiled", "map.json"))));
            var roots = document.RootElement.GetProperty("nativeAssets").EnumerateArray().Select(reference => new MapAssetRef(
                reference.GetProperty("id").GetString()!, reference.GetProperty("path").GetString()!,
                reference.GetProperty("sha256").GetString()!, reference.GetProperty("payloadVersion").GetInt32())).ToArray();
            Write(rows, scene + "/" + form, roots, null, new MapDirectoryAssetSource(folder));
        }
        Compare("asset-scenes.tsv", rows);
    }

    [Fact]
    public void Directed_closures_preserve_the_first_refusal_and_all_identifiers() =>
        WriteCases("asset-directed.tsv", MapAssetGraphCases.Directed());

    [Fact]
    public void Seeded_closures_preserve_descriptor_rows_reads_and_dependency_order() =>
        WriteCases("asset-seeds.tsv", MapAssetGraphCases.Seeded());

    static void WriteCases(string file, IEnumerable<MapAssetGraphCase> cases)
    {
        var rows = new StringBuilder();
        foreach (var entry in cases)
            Write(rows, entry.Name, entry.Roots, entry.Files, new MapAssetGraphSource(entry.Files));
        Compare(file, rows);
    }

    static void Compare(string file, StringBuilder rows)
    {
        string? output = Environment.GetEnvironmentVariable("KE_MAP_ASSET_TRACE_OUTPUT");
        if (output is null)
            Assert.Equal(File.ReadAllText(Path.Combine(Fixtures, file)).ReplaceLineEndings("\n"), rows.ToString());
        else
            File.WriteAllText(Path.Combine(output, file), rows.ToString());
    }

    static void Write(StringBuilder rows, string name, MapAssetRef[] roots, Dictionary<string, MapAssetGraphFile>? files,
        IMapAssetSource source)
    {
        Row(rows, "C", name);
        foreach (var reference in roots)
            if (reference is null)
                Row(rows, "R");
            else
                Address(rows, "R", reference);
        if (files is not null)
            foreach (var (path, file) in files)
                Row(rows, "I", Text(path), file.Status, file.Status == "bytes" ? Hex(file.Bytes) : "-");
        try
        {
            var closure = MapAssetClosure.Load(roots, new RecordingSource(rows, source));
            Row(rows, "H", closure.Hash);
            Row(rows, "O", List(closure.Roots.Select(reference => reference.Id)));
            foreach (var resource in closure.CapturedResources)
                Row(rows, "D", Text(resource.Reference.Id), Number((int)resource.Kind), Text(resource.Reference.Path),
                    resource.Reference.Sha256, Number(resource.Reference.PayloadVersion),
                    List(resource.Dependencies), Hex(SHA256.HashData(resource.Bytes.Span)));
            foreach (var asset in closure.Assets)
                Row(rows, "A", Text(asset.Id), Text(asset.MeshResourceId), Text(asset.CollisionResourceId),
                    Text(asset.SelectionResourceId), List(asset.SupportResourceIds), List(asset.MaterialResourceIds),
                    List(asset.LodResourceIds), List(asset.LightResourceIds), Float(asset.SourceUnitsToMetres),
                    Bounds(asset.RenderBounds), Bounds(asset.LodBounds), Bounds(asset.LightBounds), Text(asset.Source),
                    Text(asset.License), Text(asset.Category), asset.Textured ? "1" : "0");
        }
        catch (MapDocumentException error)
        {
            Row(rows, "E", Number((int?)error.Reason), Text(error.AssetId), Text(error.ResourceId), Text(error.Path),
                Text(error.FieldPath), Text(error.ExpectedHash), Text(error.ActualHash), Text(error.DigestKind),
                Text(error.SubjectKind), Text(error.DependencyId), Number((int?)error.ExpectedResourceKind),
                Number((int?)error.ActualResourceKind), Number(error.ActualVersion),
                error.SupportedVersions is null ? "-" : string.Join(",", error.SupportedVersions.Select(v => Number(v))),
                error.ResourceIds is null ? "-" : List(error.ResourceIds), Number(error.LineNumber),
                Number(error.BytePositionInLine), Double(error.ActualNumber), Double(error.MinimumNumber),
                Text(error.StoragePath), Number((int?)error.DocumentForm));
        }
        Row(rows, "X");
    }

    sealed class RecordingSource(StringBuilder rows, IMapAssetSource source) : IMapAssetSource
    {
        public ReadOnlyMemory<byte> Read(MapAssetRef reference)
        {
            Address(rows, "Q", reference);
            return source.Read(reference);
        }
    }

    static void Address(StringBuilder rows, string tag, MapAssetRef reference) => Row(rows, tag,
        Text(reference.Id), Text(reference.Path), Text(reference.Sha256), Number(reference.PayloadVersion));

    static void Row(StringBuilder rows, params string[] columns) => rows.AppendJoin('\t', columns).Append('\n');
    static string Text(string? value) => value is null ? "-" : Hex(Encoding.UTF8.GetBytes(value));
    static string List(IEnumerable<string> value) => string.Join(",", value.Select(Text));
    static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);
    static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";
    static string Double(double? value) => value is null ? "-" : BitConverter.DoubleToUInt64Bits(value.Value).ToString("x16", CultureInfo.InvariantCulture);
    static string Float(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
    static string Vector(Vector3 value) => string.Join(",", Float(value.X), Float(value.Y), Float(value.Z));
    static string Bounds(MapLocalBounds? value) => value is { } box ? Vector(box.Min) + "," + Vector(box.Max) : "-";
}
