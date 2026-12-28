using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapCompleteExpansionTraceTests
{
    static readonly string[] Scenes = ["cave", "river", "rooms", "shore", "stacked"];

    [Fact]
    public void Complete_expansion_matches_native_trace()
    {
        var trace = new StringBuilder();
        foreach (string scene in Scenes)
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, scene);
            string tiled = Path.Combine(folder, "tiled");
            var whole = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapScenesStorage.ReadAssets(folder, whole);
            Add("whole", whole);
            using (var pinned = MapDocumentSource.OpenTiled(tiled, MapScenesStorage.Verify()))
                Add("tiled", pinned.Manifest);
            Add("tiled-resident", MapDocumentFile.LoadTiled(tiled, MapScenesStorage.Verify()));

            void Add(string form, MapDocument document)
            {
                trace.Append(scene).Append('\t').Append(form).Append('\t');
                try
                {
                    var result = MapPrefabResolver.Expand(document, assets);
                    trace.AppendJoin('\t', result.Digest, result.AnnotationDigest, result.ClosureHash, result.SourceFingerprint ?? "-");
                }
                catch (MapDocumentException error)
                {
                    trace.AppendJoin('\t', "E", ((int?)error.Reason)?.ToString(CultureInfo.InvariantCulture),
                        error.DocumentId, error.Operation);
                }
                trace.Append('\n');
            }
        }
        Compare("complete-expansion.tsv", trace);
    }

    [Fact]
    public void Complete_expansion_refusal_order_matches_native_trace()
    {
        var trace = new StringBuilder();
        Add("preflight-before-ownership", "rooms", node => node.Remove("resolverIdentity"), limited: true);
        Add("ownership", "rooms", node => node.Remove("resolverIdentity"));
        Add("numeric-before-product", "cave", node =>
        {
            node["numericIdHighWaterMark"] = "0";
            node["placements"]![0]!["x"] = 2_000_000;
        });
        Add("numeric", "cave", node => node["numericIdHighWaterMark"] = "0");
        Add("product", "cave", node => node["placements"]![0]!["x"] = 2_000_000);
        Add("product-before-foliage", "shore", node =>
        {
            node["placements"]![0]!["x"] = 2_000_000;
            node["foliage"]!["layers"]![0]!["support"]!["surfaceId"] = "absent";
        });
        Add("foliage", "shore", node => node["foliage"]!["layers"]![0]!["support"]!["surfaceId"] = "absent");
        Compare("complete-expansion-refusals.tsv", trace);

        void Add(string label, string scene, Action<JsonObject> change, bool limited = false)
        {
            string folder = Path.Combine(MapScenesStorage.Fixtures, scene);
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "whole.json")))!.AsObject();
            change(root);
            string json = root.ToJsonString();
            var document = MapDocumentFile.ReadTextContents(json, MapScenesStorage.Verify(), "expansion trace");
            var assets = MapScenesStorage.ReadAssets(folder, document);
            var limits = limited ? new MapPrefabExpansionLimits(MaxPayloadBytes: 0) : new MapPrefabExpansionLimits();
            var error = Assert.ThrowsAny<MapDocumentException>(
                () => MapPrefabResolver.ExpandWithLimits(document, assets, new MapQueryLimits(), limits));
            trace.AppendJoin('\t', label, scene, json, ((int?)error.Reason)?.ToString(CultureInfo.InvariantCulture),
                error.FieldPath, error.Budget, error.ActualCount?.ToString(CultureInfo.InvariantCulture),
                error.Limit?.ToString(CultureInfo.InvariantCulture), error.PlacementId, error.LayerId, error.SurfaceId ?? "-");
            trace.Append('\n');
        }
    }

    static void Compare(string fixture, StringBuilder trace)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_COMPLETE_EXPANSION_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, fixture), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(fixture)).ReplaceLineEndings("\n"), trace.ToString());
    }
}
