using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapEffectiveProductTraceTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Effective_products_match_the_managed_annotations_and_support()
    {
        var trace = new StringBuilder();
        foreach (string scene in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string root = File.ReadAllText(Path.Combine(Fixtures, "maps", scene, "whole.json"));
            Append(trace, "whole-" + scene, scene, root);
            Append(trace, "tiled-" + scene, scene, root);
            if (scene == "cave")
                AppendAnnotations(trace, scene, root);
        }
        const string file = "effective-products.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_EFFECTIVE_PRODUCT_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, file), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixtures, file)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static void AppendAnnotations(StringBuilder trace, string scene, string root)
    {
        var document = Read(root);
        string placement = document.Placements.First().Id;
        const string surface = "cave-floor";
        var owner = new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, placement);
        var unframed = new MapLocalLightDoc(1, "z-light", null, new(1, .5f, -2), Vector3.One, .25f, 3, true);
        var based = unframed with { Id = "a-light", Owner = owner };
        var marker = new MapLocalMarkerDoc(1, "marker", "Entry", new(2, 1, 2), .25f, "Spawn", false, ["red", "blue"]);
        var roof = new MapRoofLinkDoc("roof-link", owner, [], [], 1.0000001f);
        var pose = new MapEffectiveTransform(.25, 1.75, .5, .125, 1.125);
        var pin = new string('a', 64);
        var poses = new[]
        {
            new MapStandaloneResourceTransform(MapPrefabChildKind.Light, based.Id, pose, pin),
            new MapStandaloneResourceTransform(MapPrefabChildKind.Marker, marker.Id, pose, pin),
            new MapStandaloneResourceTransform(MapPrefabChildKind.RoofLink, roof.Id, pose, pin),
        };
        void Case(string name, MapLocalMarkerDoc mark, MapRoofLinkDoc link, MapLocalLightDoc second,
            MapStandaloneResourceTransform[] transforms, Action<JsonNode>? tweak = null)
        {
            var copy = JsonNode.Parse(root)!;
            copy["buildingIntent"] = JsonNode.Parse(MapPrefabJson.Bytes(new MapBuildingIntent(1, [link], [], [unframed, second], [mark])
            {
                Roofs = [owner],
            }));
            copy["nativeResourceTransforms"] = JsonNode.Parse(MapPrefabJson.Bytes(transforms));
            tweak?.Invoke(copy);
            Append(trace, name, scene, copy.ToJsonString());
        }
        Case("framed-annotations", marker, roof, based, poses);
        Case("marker-v2", marker with { PayloadVersion = 2, HeightMode = MapMarkerHeightMode.Explicit, ArchetypeId = "leaf" },
            roof with { AboveY = MathF.BitDecrement(1) }, based, poses);
        var supportMarker = marker with
        {
            PayloadVersion = 2, Position = new(2.75f, 0, 2.75f), HeightMode = MapMarkerHeightMode.Support,
            SupportBinding = new(MapSupportBindingKind.Surface, surface, null, null, null, null),
        };
        Case("support-marker", supportMarker, roof, based, []);
        var turnedFloor = new MapStandaloneResourceTransform(MapPrefabChildKind.Surface, surface,
            new(0, 0.5, 0, 0.125, 1), pin);
        Case("turned-floor-marker", supportMarker, roof, based, [turnedFloor]);
        Case("turned-floor-seat", marker, roof, based, [turnedFloor], copy =>
        {
            var placed = copy["placements"]!.AsArray()[0]!;
            placed["x"] = 2.75f;
            placed["y"] = null;
            placed["z"] = 2.75f;
            placed["supportBinding"] = JsonNode.Parse("""{"kind":"Surface","surfaceId":"cave-floor"}""");
        });
        void IsolateFloor(JsonNode copy)
        {
            var floor = copy["surfaces"]!.AsArray().Single(row => (string?)row!["id"] == surface)!.DeepClone();
            var patch = copy["surfacePatches"]!.AsArray().Single(row => (string?)row!["key"]!["surfaceId"] == surface)!.DeepClone();
            patch["records"] = new JsonArray();
            copy["surfaces"] = new JsonArray(floor);
            copy["surfacePatches"] = new JsonArray(patch);
        }
        Case("isolated-turned-marker", supportMarker, roof, based, [turnedFloor], IsolateFloor);
        Case("isolated-turned-seat", marker, roof, based, [turnedFloor], copy =>
        {
            IsolateFloor(copy);
            var placed = copy["placements"]!.AsArray()[0]!;
            placed["x"] = 2.75f;
            placed["y"] = null;
            placed["z"] = 2.75f;
            placed["supportBinding"] = JsonNode.Parse("""{"kind":"Surface","surfaceId":"cave-floor"}""");
        });
        var paintPose = new MapStandaloneResourceTransform(MapPrefabChildKind.Surface, "paint-local",
            new(1.5, 0, 1.5, 0, 0.5), pin);
        var otherPose = paintPose with { OwnerId = "paint-other" };
        Case("partial-paint-product", marker, roof, based, [paintPose, otherPose], copy =>
        {
            IsolateFloor(copy);
            var refs = copy["surfaces"]!.AsArray();
            var patches = copy["surfacePatches"]!.AsArray();
            void AddSurface(string id, string? target = null)
            {
                var value = refs[0]!.DeepClone();
                value["id"] = id;
                var patch = patches[0]!.DeepClone();
                patch["key"]!["surfaceId"] = id;
                if (target is not null)
                {
                    value["role"] = "PaintOverride";
                    value["paintTargetSurfaceId"] = target;
                    value["paintPriority"] = 2;
                }
                refs.Add(value);
                patches.Add(patch);
            }
            AddSurface("other-floor");
            AddSurface(paintPose.OwnerId, surface);
            AddSurface(otherPose.OwnerId, "other-floor");
        });
        Case("roof-first-missing-target", marker, roof with { Roof = owner with { Id = "absent" } }, based, poses);
        Case("light-owner-missing", marker, roof, based with { Owner = owner with { Id = "absent" } }, poses);
        var random = new Dice(0x723b7178);
        for (int seed = 0; seed < 12; seed++)
        {
            var varied = poses.Select((row, index) => row with
            {
                Transform = pose with { Y = .25 * random.Below(50), Scale = .25 + .125 * random.Below(22) + index / 64.0 },
            }).ToArray();
            Case(FormattableString.Invariant($"seed-{seed}"), marker, roof with { AboveY = .125f * random.Below(21) },
                based with { Radius = MathF.BitIncrement(.25f * (1 + random.Below(17))) }, varied);
        }
    }

    static MapDocument Read(string root) =>
        MapDocumentFile.ReadTextContents(root, new MapDocumentLoadOptions(), "effective product trace");

    static void Append(StringBuilder trace, string name, string scene, string root)
    {
        string json = JsonNode.Parse(root)!.ToJsonString();
        string expected;
        try
        {
            var doc = Read(json);
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(Path.Combine(Fixtures, "maps", scene)));
            var input = MapEffectiveResolutionInput.FromDocument(doc, "product-trace");
            var tiled = name.StartsWith("tiled-", StringComparison.Ordinal)
                ? MapStoredSurfaceSource.Open(Path.Combine(Fixtures, "maps", scene, "tiled"))
                : null;
            if (tiled is not null)
                input = input with { Surfaces = new() };
            var product = MapEffectiveResolutionKernel.Resolve(input, assets, tiled);
            expected = Answer(product);
        }
        catch (MapDocumentException error)
        {
            expected = Refused(error);
        }
        catch (MapExactOverflowException)
        {
            expected = "E|121";
        }
        catch (ArgumentException)
        {
            expected = "E|75";
        }
        catch (InvalidOperationException)
        {
            expected = "E|75";
        }
        trace.Append(name).Append('\t').Append(scene).Append('\t').Append(json).Append('\t').Append(expected).Append('\n');
    }

    static string Refused(MapDocumentException error) =>
        FormattableString.Invariant($"E|{(int?)error.Reason}|{error.EntityId}|{error.SubjectKind}|{error.MarkerId}|{error.PlacementId}|{(int?)error.SupportStatus}");

    static string Answer(MapEffectiveResolutionProduct result)
    {
        var intent = result.CapturedBuildingIntent;
        var water = result.CapturedWater;
        return string.Join('|', new[]
        {
            result.Digest,
            result.AnnotationDigest,
            string.Join(';', result.Placements.Select(p => $"{p.PlacementId},{Bits(p.Transform.Position)},{Bits(p.Transform.YawRadians)},{Bits(p.Transform.Scale)}")),
            string.Join(';', result.PlacementSupports.Select(p => $"{p.PlacementId},{p.Support.Face?.OwnerId},{Bits(p.Support.WorldY)}")),
            string.Join(';', intent.Roofs.Select(r => $"{r.Scope},{r.Kind},{r.Id}")),
            string.Join(';', intent.RoofLinks.Select(r => $"{r.Id},{r.Roof.Id},{Bits(r.AboveY)}")),
            string.Join(';', intent.Storeys.Select(s => $"{s.Id},{s.InstanceId}")),
            string.Join(';', result.EffectiveLights.Select(l => $"{l.Id},{Point(l.Position)},{Bits(l.Radius)}")),
            string.Join(';', result.EffectiveMarkers.Select(m => $"{m.Id},{Point(m.Position)},{Bits(m.YawRadians)},{m.InstanceId}")),
            string.Join(';', result.MarkerSupports.Select(m => $"{m.MarkerId},{m.Support.Face?.OwnerId},{Bits(m.Support.WorldY)}")),
            water is null ? "-" : string.Join(';', water.Bodies.Select(b => $"{b.Id},{Bits(b.SurfaceY)}")),
            string.Join(';', result.WaterCorners.Select(w => $"{w.Key}," + string.Join(':', w.Value.Select(Point)))),
            string.Join(';', result.PaintRegions.Select(p => $"{p.Key},{p.Value.Digest}")),
        });
    }

    static string Point(MapExactPoint point) => $"{point.X},{point.Y},{point.Z}";
    static string Bits(Vector3 point) => $"{Bits(point.X)},{Bits(point.Y)},{Bits(point.Z)}";
    static string Bits(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
}
