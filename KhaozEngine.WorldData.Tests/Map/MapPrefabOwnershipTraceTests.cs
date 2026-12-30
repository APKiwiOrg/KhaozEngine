using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabOwnershipTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Standalone_owners_and_ordered_numeric_findings_match_managed_validation()
    {
        Compare("prefab-ownership.tsv", MapPrefabOwnershipCases.Directed(Fixture));
        Compare("prefab-ownership-seeds.tsv", MapPrefabOwnershipCases.Seeded());
    }

    static void Compare(string file, IEnumerable<(string Name, JsonObject Root, string Numbers)> scenes)
    {
        var lines = new StringBuilder();
        foreach (var (name, root, numbers) in scenes)
        {
            string input = root.ToJsonString();
            var document = MapDocumentFile.ReadTextContents(input, new MapDocumentLoadOptions(), name);
            lines.Append(name).Append('\t').Append(input).Append('\t').Append(numbers).Append('\t')
                .Append(Ownership(document, numbers == "indexed")).Append('\t').Append(Numeric(document, numbers)).Append('\n');
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_OWNERSHIP_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, file), lines.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, file)).ReplaceLineEndings("\n"), lines.ToString());
    }

    static string Ownership(MapDocument document, bool indexed)
    {
        try
        {
            var registry = new MapPrefabIdentityRegistry(document);
            registry.AddSurfaces(document.Surfaces.Refs.Select(surface => surface.Id));
            foreach (var (key, patch) in document.Surfaces.Patches)
                registry.AddRecords(key, patch.Records.Select(record => record.Id));
            if (indexed) registry.AddRecords(new MapPatchKey("floor", 0, 0), ["room"]);
            registry.AddPlacements(document.Placements);
            registry.Finish();
            return "ok";
        }
        catch (MapDocumentException ex) { return Refused(ex); }
    }

    static string Numeric(MapDocument document, string numbers)
    {
        bool requireMark = true;
        if (numbers != "-" && numbers != "indexed")
        {
            var options = JsonNode.Parse(numbers)!;
            document.NumericIdHighWaterMark = (long)options["mark"]!;
            requireMark = (bool?)options["require"] ?? true;
            if (options["placements"] is JsonArray placements)
                for (int index = 0; index < placements.Count; ++index)
                    document.Placements[index].NumericId = (long?)placements[index];
        }
        var findings = new List<MapDocumentFinding>();
        long maximum = MapNativeValidation.ValidateNumericIds(document, [], requireMark, findings);
        return string.Join('!', findings.Select(f => Refused(MapDocumentRefusalFactory.FromFinding(f, f.Message)))
            .Prepend(maximum.ToString(CultureInfo.InvariantCulture)));
    }

    static string Refused(MapDocumentException error)
    {
        var parts = MapRootReference.Refused(error).Split('|');
        var fields = parts.Skip(2).ToList();
        Text("instance_id", error.InstanceId);
        Text("world_id", error.WorldId);
        Text("placement_id", error.PlacementId);
        Integer("numeric_id", error.NumericId);
        Integer("expected_numeric_id", error.ExpectedNumericId);
        Integer("high_water_mark", error.HighWaterMark);
        if (error.ActualAnchor is { } anchor)
            fields.Add(FormattableString.Invariant($"actual_anchor={Hex(anchor.SurfaceId)},{anchor.SlotX},{anchor.SlotZ}"));
        return string.Join('|', fields.Order(StringComparer.Ordinal).Prepend(parts[1]).Prepend(parts[0]));

        void Text(string key, string? value)
        {
            if (value is not null) fields.Add(key + "=" + Hex(value));
        }

        void Integer(string key, long? value)
        {
            if (value is { } present) fields.Add(key + "=" + present.ToString(CultureInfo.InvariantCulture));
        }
    }

    static string Hex(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int count = Math.Min(192, bytes.Length);
        while (count > 0 && count < bytes.Length && (bytes[count] & 0xc0) == 0x80) count--;
        return Convert.ToHexStringLower(bytes.AsSpan(0, count)) + (count < bytes.Length ? "+" : "");
    }
}
