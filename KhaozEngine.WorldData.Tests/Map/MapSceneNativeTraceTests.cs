using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

[Collection("Scene trace demand observers")]
public sealed class MapSceneNativeTraceTests
{
    [Fact]
    public void Native_input_matches_ordered_managed_closure()
    {
        string work = Directory.CreateTempSubdirectory("scene-native-").FullName;
        var trace = new StringBuilder();
        try
        {
            foreach (string name in MapScenesBuilder.Names)
            {
                string folder = Path.Combine(MapScenesStorage.Fixtures, name);
                var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
                var assets = MapScenesStorage.ReadAssets(folder, document);
                using var resident = MapDocumentSource.FromDocument(document);
                using var tiled = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
                foreach (var (label, input) in new[] { ("whole", resident), ("tiled", tiled) })
                {
                    var scene = MapScenesWindow.Open(input, assets);
                    var keys = scene.Data.NativeEntries.Select(entry => entry.Key).Reverse().ToArray();
                    Write(trace, name, label, "all", scene, keys, new(), 256);
                    if (name == "river")
                        Assert.Equal(1, Write(trace, name, label, "two-keys-one-window", scene, keys.Order().Take(2).ToArray(), new(), 1));
                    if (name == "rooms") Write(trace, name, label, "empty", scene, [], new(), 0);
                }
            }
            var dense = MapSurfaceSessionFolder.Dense();
            MapSurfaceSessionFolder.Restore(work, File.ReadAllText(MapPageTrace.Fixture("session-folder.tsv")));
            using var denseInput = MapDocumentSource.OpenTiled(work);
            var denseScene = MapScenesWindow.Open(denseInput, MapAssetClosure.Load([], new MapDirectoryAssetSource(work)));
            var denseKeys = dense.Surfaces.Patches.Keys.ToArray();
            var sameWindow = denseKeys.Where(key => key.SurfaceId == "floor" && key.SlotX is -1 or 0 && key.SlotZ is -1 or 0).ToArray();
            Assert.True(sameWindow.Length >= 2);
            Write(trace, "dense", "tiled", "same-window", denseScene, sameWindow, new(MaxPageReads: 128), 256);
            Write(trace, "dense", "tiled", "empty-window", denseScene, [new("floor", 16, -17)], new(), 256);
            Boundaries(trace, denseScene, denseKeys.Where(key => key.SurfaceId == "floor").ToArray());
            LongRecordClosure(trace, work);

            string shore = Path.Combine(MapScenesStorage.Fixtures, "shore");
            var original = MapSurfaceSessionFolder.Snapshot(Path.Combine(shore, "tiled"));
            foreach (string damage in new[] { "mp0", "bp0~0", "sp0~1", "mp0 bp0~0" })
            {
                MapSurfaceSessionFolder.Restore(work, original);
                using var damaged = MapDocumentSource.OpenTiled(work);
                var scene = MapScenesWindow.Open(damaged, MapScenesStorage.ReadAssets(shore, damaged.Manifest));
                MapSurfaceSessionFolder.Damage(work, damage);
                var keys = scene.Data.NativeEntries.Select(entry => entry.Key).Reverse().ToArray();
                Write(trace, "shore", "tiled", damage, scene, keys, new(), 256, damage);
            }
        }
        finally { Directory.Delete(work, recursive: true); }
        const string fixture = "scene-native.tsv";
        Compare(fixture, trace.ToString());
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_NATIVE_PROBE") is { } probe)
            WriteProbe(probe);
    }

    static void WriteProbe(string folder)
    {
        var map = new MapDocument
        {
            Id = "scene-native-probe", Bounds = new() { MinX = -8, MinZ = -7600, MaxX = 4700, MaxZ = 8 },
            ResolverIdentity = new(1, 2), SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
        };
        for (int index = 0; index < 1000; index++)
        {
            var key = new MapPatchKey("floor", 3 * (index % 25), 3 * (index / 25));
            map.Surfaces.Patches.Add(key, MapSurfaceSessionFolder.Flat(key, 1, 1, 1, 1, 0));
        }
        AddFloor(map);
        MapDocumentFile.SaveTiled(map, folder);
    }

    static MapSurfaceRef AddFloor(MapDocument map)
    {
        var surface = new MapSurfaceRef("floor", MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, null, "");
        var sealedFloor = surface with
        {
            SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface, map.Surfaces.Patches.Select(row =>
                new KeyValuePair<MapPatchKey, string>(row.Key, MapSurfaceSemantics.PatchDigest(row.Value))))
        };
        map.Surfaces.Refs.Add(sealedFloor);
        return sealedFloor;
    }

    static void LongRecordClosure(StringBuilder trace, string work)
    {
        var map = new MapDocument
        {
            Id = "scene-native-ladder", Bounds = new() { MinX = -8, MinZ = -8, MaxX = 1800, MaxZ = 8 },
            ResolverIdentity = new(1, 2), SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
        };
        for (int index = 0; index < 8; index++)
        {
            var key = new MapPatchKey("floor", 3 * index, 0);
            var patch = MapSurfaceSessionFolder.Flat(key, 1, 1, 1, 1, 0);
            MapRecordRef? parent = index == 7 ? null : new("room-" + (index + 1).ToString(CultureInfo.InvariantCulture),
                new("floor", 3 * (index + 1), 0));
            patch.Records.Add(new MapSpaceDoc("room-" + index.ToString(CultureInfo.InvariantCulture),
                parent is null ? MapSpaceKind.Exterior : MapSpaceKind.Cave, parent, null, [], [], [], []));
            map.Surfaces.Patches.Add(key, patch);
        }
        var surface = AddFloor(map);
        for (int index = 0; index < 1026; index++)
        {
            var empty = surface with { Id = "unused-" + index.ToString("D4", CultureInfo.InvariantCulture) };
            map.Surfaces.Refs.Add(empty with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(empty, []) });
        }
        string document = JsonNode.Parse(MapDocumentFile.SaveText(map))!.ToJsonString();
        Compare("scene-native-ladder.tsv", document + "\n");
        using var source = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(document));
        var scene = MapScenesWindow.Open(source, MapAssetClosure.Load([], new MapDirectoryAssetSource(work)));
        var keys = new[] { new MapPatchKey("floor", 0, 0) };
        var limits = new MapQueryLimits();
        Write(trace, "ladder", "whole", "restricted-discovery", scene, [new("floor", 200, 200)],
            limits with { MaxPageReads = 1 }, 1);
        foreach (int allowance in Boundary(map.Surfaces.Patches.Count))
            Write(trace, "ladder", "whole", "candidates", scene, keys, limits with { MaxCandidatePatches = allowance }, 1);
        foreach (int allowance in Boundary(map.Surfaces.Patches.Count - 1))
        {
            Write(trace, "ladder", "whole", "records", scene, keys, limits with { MaxRecordReads = allowance }, 1);
            Write(trace, "ladder", "whole", "depth", scene, keys, limits with { MaxRecordDepth = allowance }, 1);
        }
    }

    static void Compare(string fixture, string text)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, fixture), text);
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(fixture)).ReplaceLineEndings("\n"), text);
    }

    static void Boundaries(StringBuilder trace, MapSceneSource scene, MapPatchKey[] keys)
    {
        var defaults = new MapQueryLimits(MaxPageReads: 128);
        var demand = new Dictionary<string, int>(StringComparer.Ordinal);
        int scopes;
        using (CapacityDemandDiagnostics.Observe(row =>
        {
            if (row.Refused || row.Requested > int.MaxValue || row.LimitName == nameof(MapSceneLimits.MaxPreparedBytes)) return;
            demand[row.LimitName] = Math.Max(demand.GetValueOrDefault(row.LimitName), (int)row.Requested);
        }))
            scopes = Write(trace, "dense", "tiled", "limits-control", scene, keys, defaults, 256);

        foreach (int allowance in Boundary(scopes))
            Write(trace, "dense", "tiled", "scopes", scene, keys, defaults, allowance);
        foreach (int allowance in Boundary(demand.GetValueOrDefault(nameof(MapQueryLimits.MaxCandidatePatches))))
            Write(trace, "dense", "tiled", "candidates", scene, keys, defaults with { MaxCandidatePatches = allowance }, 256);
        foreach (int allowance in Boundary(demand.GetValueOrDefault(nameof(MapQueryLimits.MaxPageReads))))
            Write(trace, "dense", "tiled", "pages", scene, keys, defaults with { MaxPageReads = allowance }, 256);
        Write(trace, "dense", "tiled", "two-limits", scene, keys, defaults with { MaxCandidatePatches = 0, MaxPageReads = 0 }, 256);
        Write(trace, "dense", "tiled", "unused-allowances", scene, keys,
            defaults with { MaxInspectedFaces = 0, MaxSupportIntersections = 0, Refinement = new(0, 0, 0, 0, 0, 0) }, 256);
    }

    static IEnumerable<int> Boundary(int exact) => new[] { exact, Math.Max(0, exact - 1), Math.Max(0, exact - 5) }.Distinct();

    static int Write(StringBuilder trace, string map, string storage, string label, MapSceneSource scene,
        MapPatchKey[] keys, MapQueryLimits limits, int scopes, string damage = "-")
    {
        var admission = new MapSceneAdmission(new(MaxPatchScopes: scopes));
        using var preparation = admission.BeginPreparation();
        string status = "Complete", capacity = "-", descriptors = "-", patches = "-";
        try
        {
            var acquired = MapSceneAcquisition.AcquireNative(scene.Data, keys.ToHashSet(), admission, limits);
            descriptors = string.Join(' ', acquired.Refs.Select(row => row.Id + "=" + row.SemanticSha256));
            patches = string.Join(' ', acquired.Patches.Select(row => Key(row.Key) + "=" + MapSurfaceSemantics.PatchDigest(row.Value)));
        }
        catch (Exception error) when (error is MapSceneSourceException or MapSceneCapacityException)
        {
            status = error is MapSceneSourceException refusal ? refusal.Status.ToString() : "CapacityExceeded";
            capacity = MapSceneTraceRow.Capacity(MapSceneCapacity.From(error));
        }
        var refinement = limits.Refinement ?? new();
        int[] allowances = [scopes, limits.MaxCandidatePatches, limits.MaxInspectedFaces, limits.MaxSupportIntersections,
            limits.MaxPageReads, limits.MaxRecordReads, limits.MaxRecordDepth, refinement.MaxSourceFacesPerBound,
            refinement.MaxPairChecks, refinement.MaxRefinementFaces, refinement.MaxRefinementVertices,
            refinement.MaxContextPatches, refinement.MaxContextFaces];
        int scopeCount = scopes - admission.RemainingPatchScopes;
        trace.AppendJoin('\t', map, storage, label, damage, string.Join(' ', keys.Select(Key)),
            string.Join(' ', scene.Data.Assets.Roots.Select(a => a.Sha256)),
            string.Join(',', allowances.Select(value => value.ToString(CultureInfo.InvariantCulture))),
            status, capacity, scopeCount.ToString(CultureInfo.InvariantCulture),
            descriptors.Length == 0 ? "-" : descriptors, patches.Length == 0 ? "-" : patches).Append('\n');
        return scopeCount;
    }

    static string Key(MapPatchKey key) => FormattableString.Invariant($"{key.SurfaceId},{key.SlotX},{key.SlotZ}");
}
