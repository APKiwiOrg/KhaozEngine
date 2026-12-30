using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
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
    readonly string _fault;

    internal MapPreparedRoofFixture(MapSceneSource source, int seed, string geometry, string fault, bool complete, bool whole, int distant = 0)
    {
        _fault = fault;
        Geometry = MapPreparedSpaceFixture.Make(seed, geometry, fault switch
        {
            "query-failure" => new(MaxRecordReads: 0),
            "complete-policy-depth" => new(MaxRecordDepth: 0),
            "complete-policy-refinement-faces" => new() { Refinement = new(MaxRefinementFaces: 2) },
            "complete-policy-context-faces" => new() { Refinement = new(MaxContextFaces: 1) },
            "complete-policy-source-faces" => new() { Refinement = new(MaxSourceFacesPerBound: 0) },
            "complete-policy-pairs-1" => new() { Refinement = new(MaxPairChecks: 1) },
            "complete-policy-pairs-2" => new() { Refinement = new(MaxPairChecks: 2) },
            "complete-policy-parent-order" => new() { Refinement = new(MaxRefinementFaces: 3) },
            _ => null
        }, overRoomLimit: fault == "query-failure");
        if (distant != 0)
            Geometry = Geometry with { View = SparseView(Geometry.View, geometry == "open-top", distant) };
        var view = Geometry.View;
        var context = view.EffectiveContext ?? new MapEffectiveContext(new(), new Dictionary<string, MapEffectiveTransform>(), new string('0', 64));
        if (fault == "view-incomplete")
            view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Unloaded, far: true), view.Scope, []);
        var roofs = (distant != 0 || seed % 5 == 4 ? Array.Empty<string>() : seed % 2 == 0 ? new[] { "a", "b", "c", "d" } : ["a", "b", "c"]).Select(Roof).ToArray();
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
            if (fault == "duplicate-header")
                capturedGroups[1] = capturedGroups[0];
            if (fault == "later-higher")
                capturedLinks[2] = capturedLinks[2] with { AboveY = 1.75f };
            if (fault is "nan" or "positive-infinity" or "negative-infinity" or "cold-overflow" or "cold-reference-first")
                capturedLinks[0] = capturedLinks[0] with { AboveY = fault switch
                {
                    "positive-infinity" => float.PositiveInfinity,
                    "negative-infinity" => float.NegativeInfinity,
                    "cold-overflow" => 1e-25f,
                    _ => float.NaN,
                }, Roof = fault == "cold-reference-first" ? Roof("missing") : capturedLinks[0].Roof };
            if (fault == "empty-ids")
            {
                authored[Array.FindIndex(authored, r => r.Id == "a")] = Roof("");
                capturedGroups[Array.FindIndex(capturedGroups, g => g.Id == "inner")] = new("", rooms);
                capturedLinks[0] = capturedLinks[0] with { Roof = Roof("") };
                capturedLinks[2] = capturedLinks[2] with { Roof = Roof(""), Groups = [Group("")] };
            }
        }
        var scope = new MapSceneScope(view.Scope, new(0, 0, 0, 0, 0, 0), MapSceneChannels.All);
        var witness = new MapSceneWitness("", "", "", [], [], [], [], complete, whole);
        Scene = new MapScopedScene(source, scope, witness, product, view, null);
        Resources = new MapEffectiveResources(product);
    }

    static MapScopedSurfaces SparseView(MapScopedSurfaces source, bool open, int distant)
    {
        var set = new MapSurfaceSet();
        foreach (var surface in source.Surfaces)
            if (!open || surface.Id == "floor")
                set.Refs.Add(surface with { IndoorSpan = null });
        foreach (var read in source.Witness.Present)
        {
            if (open && read.Key.SurfaceId != "floor") continue;
            Assert.True(source.TryAcquiredPatch(read.Key, out var acquired, out _));
            var patch = acquired!.Clone();
            if (read.Key.SurfaceId == "floor")
            {
                patch.Records.RemoveAll(row => row is MapCavePortal or MapBoundaryChain || row.Id == "c-outside");
                if (open)
                {
                    int slot = patch.Records.FindIndex(row => row is MapSpaceFootprint);
                    patch.Records[slot] = (MapSpaceFootprint)patch.Records[slot] with { Upper = new(MapBoundKind.OpenTop, null, null) };
                }
            }
            set.Patches.Add(read.Key, patch);
        }
        for (int i = 0; i < distant; i++)
        {
            var key = new MapPatchKey(open ? "floor" : "other-ceiling", 128 + i, 128);
            set.Patches.Add(key, new MapSurfacePatch
            {
                Key = key, Width = 1, Depth = 1, Heights = new int[4],
                Cells = [new(1, 0, default, 0, default, default)], Presence = [1],
            });
        }
        return MapScopedSurfaces.CompleteView(set);
    }

    internal static MapSceneSource Capture(MapDocumentSource documents) => MapSceneSource.Capture(documents,
        MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory))).Source!;

    internal IEnumerable<MapFramePoint> Points()
    {
        var centre = Geometry.Centres[0];
        var frame = Scene.SurfaceView.Scope.Frame;
        float x = centre.X.ToSingle(), z = centre.Z.ToSingle();
        float localX = x - frame.X * WorldFrame.Grid, localZ = z - frame.Z * WorldFrame.Grid;
        yield return new(frame, new(localX, MathF.BitDecrement(1.5f), localZ));
        yield return new(frame, new(localX, 1.5f, localZ));
        yield return new(frame, new(localX, MathF.BitIncrement(1.5f), localZ));
        var otherFrame = new WorldFrame((short)(frame.X + 1), frame.Z);
        yield return new(otherFrame, new(localX - WorldFrame.Grid, 1.25f, localZ));
        yield return new(frame, new(localX, -1, localZ));
        yield return new(frame, new(Scene.SurfaceView.Scope.LocalMin.X - 2, 1.25f, localZ));
        if (_fault is "missing-room" or "later-higher")
        {
            yield return new(frame, new(localX, 1.125f, localZ));
            yield return new(frame, new(localX, _fault == "missing-room" ? 1.375f : 1.625f, localZ));
        }
    }

    internal long BytesBeforeTransform()
    {
        var view = Scene.SurfaceView;
        var plan = new MapMembershipDemandPlan(view, MapSpaceGeometry.Records(view).ToArray());
        var patchKey = view.Witness.Present.First(row => plan.Patches.ContainsKey(row.Key)).Key;
        Assert.True(view.TryAcquiredPatch(patchKey, out var patch, out _));
        var surface = view.Surfaces.Single(row => row.Id == patchKey.SurfaceId);
        var local = MapSurfaceCompiler.Compile(new MapValidatedSurfacePatch(surface, patch!), plan.Patches[patchKey],
            MapSurfaceCompiler.MaxFacesPerPatch);
        var admission = new MapSceneAdmission(new MapSceneLimits());
        decimal? transformed = null;
        admission.RequestingBytes = requested =>
        {
            if (requested - admission.WorkspaceBytes - admission.RetainedBytes == 2L * local.InventoryBytes)
                transformed ??= requested;
        };
        var baseline = MapRoofEvaluationBuffer.Prepare(Scene, admission);
        Assert.NotNull(baseline.Buffer);
        Assert.NotNull(transformed);
        return checked((long)transformed.Value - 1);
    }

    static MapPrefabReference Roof(string id) => new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, id);
    static MapPrefabReference Room(string id) => new(MapPrefabReferenceScope.World, MapPrefabChildKind.Record, id);
    static MapPrefabReference Group(string id) => new(MapPrefabReferenceScope.World, MapPrefabChildKind.RoofGroup, id);
}
