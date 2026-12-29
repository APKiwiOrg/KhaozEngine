using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabChildRuleTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Child_and_annotation_refusals_preserve_managed_diagnostics_and_order()
    {
        Compare("prefab-child-rules.tsv", MapPrefabChildRuleCases.Directed(Fixture));
        Compare("prefab-child-rule-seeds.tsv", MapPrefabChildRuleCases.Seeded(Fixture));
    }

    static void Compare(string filename, IEnumerable<MapPrefabChildRuleCases.Row> rows)
    {
        var trace = new StringBuilder();
        foreach (var row in rows)
            trace.Append(row.Name).Append('\t').Append(row.Mode).Append('\t').Append(row.Edit).Append('\t')
                .Append(row.Input).Append('\t').Append(Answer(row)).Append('\n');
        if (Environment.GetEnvironmentVariable("KE_MAP_CHILD_RULE_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, filename), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, filename)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static string Answer(MapPrefabChildRuleCases.Row row)
    {
        try
        {
            if (row.Mode == "asset")
            {
                using var input = JsonDocument.Parse(row.Input);
                MapPrefabValidation.RequireAsset(MapPrefabJson.Read<MapPrefabAsset>(input.RootElement));
                return "ok";
            }
            var child = Edited(MapPrefabJson.ReadChild(row.Input), row.Edit);
            switch (row.Mode)
            {
                case "light": MapPrefabValidation.RequireLight(((MapPrefabLightChild)child).Value); break;
                case "shadow":
                    var light = ((MapPrefabLightChild)child).Value;
                    light.ShadowExclusion!.Validate(light.Owner is not null);
                    break;
                case "marker": MapMarkerValidation.Require(((MapPrefabMarkerChild)child).Value); break;
                default: MapPrefabValidation.RequireAsset(new MapPrefabAsset(1, "trace", [child])); break;
            }
            return "ok";
        }
        catch (MapDocumentException error)
        {
            string first = Refused(error);
            return error.Findings is { Count: > 0 } findings
                ? string.Join('!', findings.Select(f => Refused(MapDocumentRefusalFactory.FromFinding(f, f.Message))).Prepend(first))
                : first;
        }
    }

    static MapPrefabChild Edited(MapPrefabChild child, string edit)
    {
        var pose = child.LocalTransform;
        float infinity = float.PositiveInfinity;
        float negativeZero = BitConverter.UInt32BitsToSingle(0x80000000);
        switch (edit)
        {
            case "-": return child;
            case "key-enum": return child with { Key = child.Key with { Kind = (MapPrefabChildKind)37 } };
            case "local-position": return child with { LocalTransform = new(new(infinity, infinity, 0), infinity, 0) };
            case "local-yaw": return child with { LocalTransform = pose with { YawRadians = infinity, Scale = 0 } };
            case "placement-position":
                var placement = ((MapPrefabPlacementChild)child).Value;
                placement.Y = infinity;
                placement.Scale = 0;
                return child;
            case "numeric-id": ((MapPrefabPlacementChild)child).Value.NumericId = 7; return child;
            case "missing-water": return ((MapPrefabWaterChild)child) with { Value = null! };
            case "null-tag": ((MapPrefabPlacementChild)child).Value.Tags.Add(null!); return child;
            case "roof-height":
                var roof = (MapPrefabRoofChild)child;
                return roof with { Value = roof.Value with { AboveY = infinity } };
        }
        if (child is MapPrefabLightChild lamp)
        {
            var l = lamp.Value;
            return lamp with { Value = edit switch
            {
                "light-position" => l with { Position = new(0, infinity, infinity), Colour = new(infinity, 0, 0) },
                "light-colour" => l with { Colour = new(0, 0, infinity) },
                "owner-enums" => l with { Owner = l.Owner! with { Scope = (MapPrefabReferenceScope)7, Kind = (MapPrefabChildKind)37 } },
                "sphere-infinite" => l with { ShadowExclusion = l.ShadowExclusion! with { Radius = infinity } },
                "shadow-enum" => l with { ShadowExclusion = l.ShadowExclusion! with { Kind = (MapLightShadowExclusionKind)7 } },
                _ => throw new ArgumentOutOfRangeException(nameof(edit), edit, null),
            } };
        }
        var marker = (MapPrefabMarkerChild)child;
        var m = marker.Value;
        return marker with { Value = edit switch
        {
            "marker-findings" => m with { Position = new(infinity, negativeZero, infinity), YawRadians = infinity, Tags = ["tag", null!, null!] },
            "marker-y" => m with { Position = new Vector3(m.Position.X, infinity, m.Position.Z) },
            "negative-zero" => m with { Position = new Vector3(m.Position.X, negativeZero, m.Position.Z) },
            "height-enum" => m with { HeightMode = (MapMarkerHeightMode)7 },
            "binding-height" => m with { SupportBinding = m.SupportBinding! with { ReferenceY = infinity, SearchBelow = -1 } },
            "binding-enum" => m with { SupportBinding = m.SupportBinding! with { Kind = (MapSupportBindingKind)7, SpaceId = null } },
            _ => throw new ArgumentOutOfRangeException(nameof(edit), edit, null),
        } };
    }

    static string Refused(MapDocumentException error)
    {
        var parts = MapRootReference.Refused(error).Split('|');
        var fields = parts.Skip(2).ToList();
        fields.AddRange(MapRefusalRow.Of(error).Split('|').Where(field =>
            field.StartsWith("reference_path=", StringComparison.Ordinal) ||
            field.StartsWith("actual_anchor=", StringComparison.Ordinal)));
        Text("expected_child_kind", error.ExpectedChildKind?.ToString());
        Text("marker_id", error.MarkerId);
        Text("instance_id", error.InstanceId);
        if (error.NumericId is { } number)
            fields.Add(FormattableString.Invariant($"numeric_id={number}"));
        return string.Join('|', fields.Order(StringComparer.Ordinal).Prepend(parts[1]).Prepend(parts[0]));

        void Text(string key, string? value)
        {
            if (value is not null)
                fields.Add(key + "=" + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value)));
        }
    }
}
