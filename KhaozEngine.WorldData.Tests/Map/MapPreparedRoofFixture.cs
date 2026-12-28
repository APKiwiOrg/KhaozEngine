using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed class MapPreparedRoofFixture
{
    internal MapPreparedSpaceFixture Geometry { get; }
    internal MapScopedScene Scene { get; }
    internal MapEffectiveResources Resources { get; }

    internal MapPreparedRoofFixture(MapSceneSource source, int seed, string geometry, string fault, bool complete, bool whole)
    {
        Geometry = MapPreparedSpaceFixture.Make(seed, geometry, fault == "query-failure" ? new(MaxRecordReads: 0) : null);
        var view = Geometry.View;
        var context = view.EffectiveContext ?? new MapEffectiveContext(new(), new Dictionary<string, MapEffectiveTransform>(), new string('0', 64));
        if (fault == "view-incomplete")
            view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Unloaded, far: true), view.Scope, []);
        var roofs = (seed % 5 == 4 ? Array.Empty<string>() : seed % 2 == 0 ? new[] { "a", "b", "c", "d" } : ["a", "b", "c"]).Select(Roof).ToArray();
        MapPrefabReference[] rooms = seed % 3 == 0 ? [Room("d-room")] : [];
        var groups = roofs.Length == 0 ? [] : new MapRoofGroupDoc[] { new("outer", rooms), new("inner", rooms) };
        var links = roofs.Length == 0 ? [] : new MapRoofLinkDoc[]
        {
            new("a", Roof("a"), rooms, [], 1.5f),
            new("b", Roof("b"), [], [Group("outer")], seed % 2 == 0 ? 1.5f : 1.75f),
            new("c", Roof("a"), [], [Group("inner")], 1.25f),
        };
        var intent = new MapBuildingIntent(1, links, groups, [], []) { Roofs = roofs };
        var placements = roofs.Select(r => new MapResolvedPlacement(r.Id, "mesh", "roof", null, new(default, 0, 1), [])).ToArray();
        var product = new MapEffectiveResolutionProduct(context, MapDocumentSurfaceSource.Capture(new MapDocument()),
            placements, [], null, intent, new Dictionary<string, MapExactPoint>(),
            new Dictionary<string, IReadOnlyList<MapExactPoint>>(), [], [], [], view.Scope.Limits);
        var captured = product.CapturedBuildingIntent;
        if (roofs.Length != 0)
        {
            var authored = Assert.IsType<MapPrefabReference[]>(captured.Roofs);
            var capturedGroups = Assert.IsType<MapRoofGroupDoc[]>(captured.RoofGroups);
            var capturedLinks = Assert.IsType<MapRoofLinkDoc[]>(captured.RoofLinks);
            if (seed % 2 == 0) Array.Reverse(authored);
            if (fault == "duplicate-roof") authored[1] = authored[0];
            if (fault == "duplicate-group") capturedGroups[1] = capturedGroups[0];
            if (fault == "nested-group") capturedGroups[1] = capturedGroups[1] with { Rooms = [Group("inner")] };
            if (fault == "missing-room") capturedLinks[0] = capturedLinks[0] with { Rooms = [Room("missing")] };
            if (fault == "repeated-room") capturedLinks[0] = capturedLinks[0] with { Rooms = [Room("d-room"), Room("d-room")], Groups = [Group("outer")] };
            if (fault is "bad-first-link" or "threshold-first" or "missing-roof")
                capturedLinks[0] = capturedLinks[0] with { Roof = Roof("missing") };
            if (fault is "bad-first-link" or "threshold-first")
                capturedLinks[fault == "bad-first-link" ? 1 : 0] = capturedLinks[fault == "bad-first-link" ? 1 : 0] with { AboveY = 1e-25f };
            if (fault is "missing-group" or "duplicate-roof" or "duplicate-group")
                capturedLinks[0] = capturedLinks[0] with { Groups = [Group("missing")], AboveY = fault == "missing-group" ? 1.5f : 1e-25f };
        }
        var scope = new MapSceneScope(view.Scope, new(0, 0, 0, 0, 0, 0), MapSceneChannels.All);
        var witness = new MapSceneWitness("", "", "", [], [], [], [], complete, whole);
        Scene = new MapScopedScene(source, scope, witness, product, view, null);
        Resources = new MapEffectiveResources(product);
    }

    internal static MapSceneSource Capture(MapDocumentSource documents) => MapSceneSource.Capture(documents,
        MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory))).Source!;

    internal IEnumerable<MapFramePoint> Points()
    {
        var start = Geometry.PortalPoints[0];
        var end = Geometry.PortalPoints[2];
        var frame = Scene.SurfaceView.Scope.Frame;
        var floor = Scene.SurfaceView.Surfaces.Single(s => s.Id == "floor").Frame;
        var halfRow = floor.CellUnitMetres.Exact().Divide(new(2, 1));
        if (floor.RowDirection == MapRowDirection.NegativeZ) halfRow = halfRow.Negate();
        float x = start.X.Add(end.X).Divide(new(2, 1)).ToSingle();
        float z = start.Z.Add(halfRow).ToSingle();
        float localX = x - frame.X * WorldFrame.Grid, localZ = z - frame.Z * WorldFrame.Grid;
        yield return new(frame, new(localX, MathF.BitDecrement(1.5f), localZ));
        yield return new(frame, new(localX, 1.5f, localZ));
        yield return new(frame, new(localX, MathF.BitIncrement(1.5f), localZ));
        var otherFrame = new WorldFrame((short)(frame.X + 1), frame.Z);
        yield return new(otherFrame, new(localX - WorldFrame.Grid, 1.25f, localZ));
        yield return new(frame, new(localX, -1, localZ));
        yield return new(frame, new(Scene.SurfaceView.Scope.LocalMin.X - 2, 1.25f, localZ));
    }

    static MapPrefabReference Roof(string id) => new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, id);
    static MapPrefabReference Room(string id) => new(MapPrefabReferenceScope.World, MapPrefabChildKind.Record, id);
    static MapPrefabReference Group(string id) => new(MapPrefabReferenceScope.World, MapPrefabChildKind.RoofGroup, id);
}
