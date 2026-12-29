using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabDocumentTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Authored_document_refusals_match_native_structure_checks()
    {
        var rows = new StringBuilder();
        var cases = new MapPrefabDocumentCases(Fixture);
        foreach (var (name, input) in cases.Directed().Concat(cases.Seeded()))
        {
            string text = input.ToJsonString();
            var document = MapDocumentFile.ReadTextContents(text, new MapDocumentLoadOptions(), "prefab document trace");
            var findings = MapPrefabValidation.ValidateFindings(document, null);
            string result = findings.Count == 0 ? "ok" : string.Join('!', findings.Select(Fields));
            rows.Append(name).Append('\t').Append(text).Append('\t');
            if (name == "tiled-prism-missing-storey")
            {
                string tiled = File.ReadAllText(Path.Combine(Fixture, "maps", "rooms", "tiled", "map.json"));
                JsonObject manifest = JsonNode.Parse(tiled)!.AsObject();
                manifest.Remove("buildingIntent");
                rows.Append(manifest.ToJsonString()).Append('\t');
            }
            rows.Append(result).Append('\n');
        }
        var canonical = cases.CanonicalSize();
        string canonicalText = canonical.ToJsonString();
        var canonicalDocument = MapDocumentFile.ReadTextContents(canonicalText, new MapDocumentLoadOptions(), "canonical prefab trace");
        long written = MapPrefabJson.Bytes(canonicalDocument.Prefabs!).LongLength;
        Assert.True(Encoding.UTF8.GetByteCount(canonical["prefabs"]!.ToJsonString()) < written - 1);
        MapPrefabCapacity.RequirePayloadBytes(written, "Prefab", maximumPayloadBytes: written);
        rows.AppendJoin('\t', "canonical-" + written.ToString(CultureInfo.InvariantCulture), canonicalText, "ok").Append('\n');
        var refused = Assert.Throws<MapDocumentException>(() =>
            MapPrefabCapacity.RequirePayloadBytes(written, "Prefab", maximumPayloadBytes: written - 1));
        rows.AppendJoin('\t', "canonical-" + (written - 1).ToString(CultureInfo.InvariantCulture), canonicalText,
            MapRootReference.Refused(refused)).Append('\n');

        const string file = "prefab-document.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_DOCUMENT_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, file), rows.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, file)).ReplaceLineEndings("\n"), rows.ToString());
    }

    internal static string Fields(MapDocumentFinding finding)
    {
        var error = MapDocumentRefusalFactory.FromFinding(finding, finding.Message);
        string[] basis = MapRootReference.Refused(error).Split('|');
        var fields = basis.Skip(2).ToList();
        fields.AddRange(MapRefusalRow.Of(error).Split('|').Where(field =>
            field.StartsWith("reference_path=", StringComparison.Ordinal) ||
            field.StartsWith("actual_anchor=", StringComparison.Ordinal)));
        Text("document_id", error.DocumentId);
        Text("instance_id", error.InstanceId);
        Text("world_id", error.WorldId);
        Text("placement_id", error.PlacementId);
        Text("marker_id", error.MarkerId);
        Text("marker_name", error.MarkerName);
        if (error.MarkerIds is { } markerIds)
            fields.Add("marker_ids=" + string.Join(',', markerIds.Select(value => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value)))));
        Text("expected_child_key_kind", error.ExpectedChild?.Kind.ToString());
        Text("expected_child_key", error.ExpectedChild?.Key);
        Text("expected_child_kind", error.ExpectedChildKind?.ToString());
        Text("digest_kind", error.DigestKind);
        Integer("expected_resource_kind", (int?)error.ExpectedResourceKind);
        Integer("actual_resource_kind", (int?)error.ActualResourceKind);
        Integer("reference_scope", (int?)error.ReferenceScope);
        Integer("attachment_kind", (int?)error.AttachmentKind);
        Integer("payload_version", error.PayloadVersion);
        Integer("resolver_version", error.ResolverVersion);
        Integer("expected_resolver_version", error.ExpectedResolverVersion);
        Integer("support_recipe", (int?)error.SupportRecipe);
        Integer("expected_support_recipe", (int?)error.ExpectedSupportRecipe);
        Integer("numeric_id", error.NumericId);
        Integer("minimum_number", error.MinimumNumber is { } min ? BitConverter.DoubleToInt64Bits(min) : null);
        return string.Join('|', fields.Distinct().Order(StringComparer.Ordinal).Prepend(basis[1]).Prepend(basis[0]));

        void Text(string key, string? value)
        {
            if (value is not null)
                fields.Add(key + "=" + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value)));
        }

        void Integer(string key, long? value)
        {
            if (value is { } present)
                fields.Add(key + "=" + present.ToString(CultureInfo.InvariantCulture));
        }
    }
}
