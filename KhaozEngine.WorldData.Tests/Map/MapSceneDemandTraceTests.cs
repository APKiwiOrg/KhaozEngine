using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneDemandTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Discovery_matches_draw_bounds_physical_bounds_and_key_admission()
    {
        var output = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        foreach (string form in new[] { "whole", "tiled" })
        {
            string folder = Path.Combine(Fixture, "maps", scene);
            using var document = form == "whole"
                ? MapDocumentSource.FromDocument(MapDocumentFile.ReadTextContents(
                    File.ReadAllText(Path.Combine(folder, "whole.json")), new(), "scene demand"))
                : MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            var assets = MapAssetClosure.Load(document.Manifest.NativeAssets, new MapDirectoryAssetSource(folder));
            var ready = MapSceneSource.Capture(document, assets).Source!;
            foreach (var query in new[]
            {
                new Query("near", -2, -2, 2, 2, -2, -2, 2, 2, 0, MapSceneChannels.Terrain | MapSceneChannels.Placements, 4096),
                new Query("motion", -1, 0, 1, 1, 3, 3, 4, 4, 4, MapSceneChannels.Placements | MapSceneChannels.Annotations, 4096),
                new Query("physical", -3, -3, 3, 3, 40, 40, 41, 41, 0, MapSceneChannels.Placements, 4096),
                new Query("none", 40, 40, 41, 41, 40, 40, 41, 41, 0, 0, 4096),
            })
                Append(output, scene, form, ready, query);
            if (scene == "shore")
            {
                foreach (int limit in new[] { 0, 1, 5, 12 })
                {
                    var capped = MapSceneSource.Capture(document, assets, new(MaxSelectedResources: limit)).Source!;
                    Append(output, scene, form, capped, new("limit", -4, -4, 4, 4, -4, -4, 4, 4, 0,
                        MapSceneChannels.Terrain | MapSceneChannels.Placements, limit));
                }
                Append(output, scene, form, ready, new("foliage-owner", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-seat", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-unavailable", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-bytes-equal", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-bytes-below", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
                Append(output, scene, form, ready, new("foliage-placement-limit", -2, -2, 2, 2, 40, 40, 41, 41, 0, 0, 4096));
            }
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_DEMAND_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, "scene-demand.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "scene-demand.tsv")).ReplaceLineEndings("\n"), output.ToString());
    }

    static void Append(StringBuilder output, string scene, string form, MapSceneSource source, Query q)
    {
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(q.MinX, q.MinZ), new(q.MaxX, q.MaxZ), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(q.DrawMinX, -20, q.DrawMinZ, q.DrawMaxX, 20, q.DrawMaxZ),
            q.Channels, q.Padding);
        long bytes = q.Name switch
        {
            "foliage-bytes-equal" => 652,
            "foliage-bytes-below" => 651,
            _ => source.Data.Limits.MaxPreparedBytes,
        };
        var limits = source.Data.Limits with { MaxPreparedBytes = bytes };
        var admission = new MapSceneAdmission(limits,
            foliageLimits: q.Name == "foliage-placement-limit" ? new(MaxPlacements: 0) : null);
        string? discovered = null;
        admission.ObserveAcquisition().Boundary = boundary =>
        {
            if (boundary is { Entering: true, Stage: MapAcquisitionStage.NativeInput })
                discovered = Keys(admission.AdmittedResources);
        };
        bool missingOwner = q.Name is "foliage-unavailable" or "foliage-bytes-equal" or "foliage-bytes-below";
        var answer = q.Name.StartsWith("foliage-", StringComparison.Ordinal)
            ? MapSceneAcquisition.Run(source, scope, admission,
                new([], new HashSet<MapSceneResourceKey> { new("Placement", missingOwner ? "absent" : "roof") },
                    q.Name == "foliage-seat" ? [scope.Surfaces] : []))
            : MapSceneAcquisition.Run(source, scope, admission);
        string required = discovered ?? Keys(answer.Witness.Required);
        string unavailable = string.Join(',', answer.Witness.Unavailable.Select(key => key.Kind + ":" + key.Id));
        var shape = new[] { q.MinX, q.MinZ, q.MaxX, q.MaxZ, q.DrawMinX, q.DrawMinZ, q.DrawMaxX, q.DrawMaxZ, q.Padding };
        output.AppendJoin('\t', scene, form, q.Name, string.Join(',', shape.Select(v => v.ToString(CultureInfo.InvariantCulture))),
            ((int)q.Channels).ToString(CultureInfo.InvariantCulture), q.Limit.ToString(CultureInfo.InvariantCulture),
            answer.Status.ToString(), answer.Witness.ScopeDigest, required, unavailable,
            answer.Work.Memberships.ToString(CultureInfo.InvariantCulture), answer.Work.IndexNodesVisited.ToString(CultureInfo.InvariantCulture),
            answer.Capacity?.LimitName ?? "-", answer.Capacity?.Requested.ToString(CultureInfo.InvariantCulture) ?? "-").Append('\n');
    }

    static string Keys(IEnumerable<MapSceneResourceKey> keys) =>
        string.Join(',', keys.OrderBy(key => key.Kind, StringComparer.Ordinal)
            .ThenBy(key => key.Id, StringComparer.Ordinal).Select(key => key.Kind + ":" + key.Id));

    sealed record Query(string Name, int MinX, int MinZ, int MaxX, int MaxZ,
        int DrawMinX, int DrawMinZ, int DrawMaxX, int DrawMaxZ, int Padding, MapSceneChannels Channels, int Limit);
}
