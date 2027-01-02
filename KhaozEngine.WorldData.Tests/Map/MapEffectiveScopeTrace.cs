using System;

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapEffectiveAcquisitionTraceTests
{
    [Fact]
    public void Composed_local_scopes_match_the_observed_managed_requests()
    {
        var text = new StringBuilder();
        var doc = new MapDocument { Id = "posed-local-window" };
        doc.Surfaces.Refs.Add(new("floor", MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, null, new string('a', 64)));
        for (int index = 0; index < 24; index++)
        {
            var pose = new MapEffectiveTransform(10.625 * index, 2, -12.75 * index, 0.31 * index, 0.0625 * (index + 1));
            int x = index - 8, z = 12 - index;
            var scope = new MapSurfaceScope(WorldFrame.Origin, new(x, z), new(x + 6, z + 8), -1, 3,
                [MapSurfaceRole.SupportFloor], null, new());
            var poses = new Dictionary<string, MapEffectiveTransform>(System.StringComparer.Ordinal) { ["Surface:floor"] = pose };
            var context = new MapEffectiveContext(doc.Surfaces, poses, new string('b', 64));
            var native = new ScopeObserver(MapDocumentSurfaceSource.Capture(doc));
            using var session = new MapComposedSurfaceSource(context, native).OpenAcquisition(scope);
            var local = native.Applied!;
            Row(text, FormattableString.Invariant($"{x},{z},{x + 6},{z + 8}"), Pose(pose),
                string.Join(',', Bits(local.LocalMin.X), Bits(local.LocalMin.Y), Bits(local.LocalMax.X), Bits(local.LocalMax.Y),
                    local.MinY is null ? "-" : Bits(local.MinY.Value), local.MaxY is null ? "-" : Bits(local.MaxY.Value)));
        }
        Compare("effective-local-scopes.tsv", text);
    }

    static void MakeCollapsedScene(Dictionary<string, Scene> scenes)
    {
        var source = scenes["shore"];
        var poses = new Dictionary<string, MapEffectiveTransform>(System.StringComparer.Ordinal);
        foreach (var row in source.Document.Surfaces.Refs)
            poses["Surface:" + row.Id] = new(0, 0, 0, 0.17, 0.00000001);
        var context = new MapEffectiveContext(source.Document.Surfaces, poses, new string('e', 64));
        scenes.Add("collapsed", new(source.Map, source.Document, context));
    }

    /// <summary>Rows of ground whose strips, links and rooms stand in patches that a window at the western end does not meet.</summary>
    static void MakeGroundScenes(Dictionary<string, Scene> scenes)
    {
        var document = WindowGroundFixtures.Document();
        var ground = document.Surfaces;
        var storeys = document.BuildingIntent!.Storeys;
        scenes.Add("ground", new("cave", scenes["cave"].Document, new MapEffectiveContext(ground, new Dictionary<string, MapEffectiveTransform>(), new string('e', 64), storeys)));
        var pose = new MapEffectiveTransform(10, 0.5, 20, 0.25, 2);
        var poses = ground.AllRecords().Select(r => MapEffectiveContext.Key(MapPrefabChildKind.Record, r.Id))
            .Append(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "ground")).ToDictionary(key => key, _ => pose, System.StringComparer.Ordinal);
        scenes.Add("ground-torn", new("cave", scenes["cave"].Document, new MapEffectiveContext(WindowGroundFixtures.Torn(), new Dictionary<string, MapEffectiveTransform>(), new string('d', 64), storeys)));
        scenes.Add("ground-turned", new("cave", scenes["cave"].Document, new MapEffectiveContext(ground, poses, new string('f', 64), storeys)));
    }

    const string Way = "way-";

    /// <summary>Maps whose own ground is the native source, so that a window reads each floor by its pose.</summary>
    static void MakeLineScenes(Dictionary<string, Scene> scenes)
    {
        foreach (LineWay way in Enum.GetValues<LineWay>())
        {
            var (document, assets) = MapScenesThroughLine.Build(way);
            var context = ((IMapEffectiveSurfaceContext)MapPrefabResolver.Expand(document, assets).SurfaceSource).EffectiveContext;
            scenes.Add(Way + way, new("-", new MapDocument { Id = "effective-trace", Surfaces = context.Surfaces }, context));
        }
    }

    /// <summary>A cave on a floor with a pose, so each of its cells is looked at. Its ceiling names a space of a third floor, which is new to the window, so the bounds are collected twice.</summary>
    static void MakeCaveOfTwoPasses(Dictionary<string, Scene> scenes)
    {
        const int side = 60;
        MapPatchKey floor = new("cave-floor", 0, 0), roof = new("cave-roof", 0, 0), third = new("third-floor", 40, 0);
        var set = new MapSurfaceSet();
        foreach (var (key, role, size) in new[] { (floor, MapSurfaceRole.SupportFloor, side), (roof, MapSurfaceRole.Ceiling, 1), (third, MapSurfaceRole.SupportFloor, 1) })
        {
            set.Refs.Add(new(key.SurfaceId, MapLatticeFrame.ImportedMetreCentimetre, role, MapPresencePolicy.Native, null, null, new string('a', 64)));
            set.Patches.Add(key, KhaozEngine.Tests.MapDoc.MixedResolutionFixtures.Patch(key, size, size, (_, _) => 0));
        }
        set.Patches[floor].Records.AddRange([WindowGroundFixtures.Space("cave"), new MapSpaceFootprint("cave-cells", new("cave", floor), floor,
            [.. from z in Enumerable.Range(0, side) from x in Enumerable.Range(0, side) select z * MapPatchKey.SlotCells + x],
            new(MapBoundKind.SupportFloor, floor.SurfaceId, null), new(MapBoundKind.Ceiling, roof.SurfaceId, null))]);
        set.Patches[roof].Records.Add(WindowGroundFixtures.Space("attic") with { Parent = new("yard", third) });
        set.Patches[third].Records.Add(WindowGroundFixtures.Space("yard"));
        var poses = new Dictionary<string, MapEffectiveTransform>(System.StringComparer.Ordinal) { ["Surface:" + floor.SurfaceId] = new(0, 0, 0, 0, 1) };
        scenes.Add("cave-of-two-passes", new("cave", scenes["cave"].Document, new MapEffectiveContext(set, poses, new string('b', 64))));
    }

    static void MakeIncidentScene(Dictionary<string, Scene> scenes)
    {
        var source = scenes["cave"];
        var surfaces = source.Context.Surfaces.Clone();
        var parent = source.Document.Surfaces.Patches.Values
            .SelectMany(patch => patch.Records.OfType<MapSpaceDoc>().Select(row => new MapRecordRef(row.Id, patch.Key)))
            .First();
        var frame = new MapLatticeFrame(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
        var floor = new MapPatchKey("incident-floor", 1, 0);
        var bridge = new MapPatchKey("incident-bridge", 1, 0);
        surfaces.Refs.Add(new(floor.SurfaceId, frame, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, null, new string('a', 64)));
        surfaces.Refs.Add(new(bridge.SurfaceId, frame, MapSurfaceRole.Ceiling,
            MapPresencePolicy.Native, null, null, new string('b', 64)));
        // One cell of the bridge covers four slots of this ceiling, which has no patch.
        const string fine = "incident-fine";
        surfaces.Refs.Add(new(fine, frame with { CellUnitMetres = new(1, 128) }, MapSurfaceRole.Ceiling,
            MapPresencePolicy.Native, null, null, new string('c', 64)));
        surfaces.Patches.Add(floor, Patch(floor));
        var incident = Patch(bridge);
        incident.Records.Add(new MapSpaceFootprint("incident-footprint", parent, bridge, [0],
            new(MapBoundKind.SupportFloor, floor.SurfaceId, null), new(MapBoundKind.Ceiling, fine, null)));
        surfaces.Patches.Add(bridge, incident);
        scenes.Add("incidence", new(source.Map, source.Document,
            new MapEffectiveContext(surfaces, source.Context.Transforms, new string('d', 64), source.Context.Storeys)));

        static MapSurfacePatch Patch(MapPatchKey key) =>
            new() { Key = key, Width = 1, Depth = 1, Heights = new int[4], Cells = new MapSurfaceCell[1], Presence = [1] };
    }

    static string Bits(float value) => System.BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);

    sealed class ScopeObserver(IMapSurfaceAcquisitionSource source) : IMapSurfaceAcquisitionSource
    {
        internal MapSurfaceScope? Applied { get; private set; }
        public string SnapshotId => source.SnapshotId;
        public string RootSha256 => source.RootSha256;
        public IReadOnlyList<MapSurfaceRef> Surfaces => source.Surfaces;
        public MapPatchRead ReadPatch(MapPatchKey key) => source.ReadPatch(key);
        public MapPatchFindResult FindPatches(MapSurfaceScope scope) => source.FindPatches(scope);
        public IMapSurfaceAcquisitionSession OpenAcquisition(MapSurfaceScope scope)
        {
            Applied = scope;
            return source.OpenAcquisition(scope);
        }
    }
}
