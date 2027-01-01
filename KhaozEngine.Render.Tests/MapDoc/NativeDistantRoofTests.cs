using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeDistantRoofTests
{
    /// <summary>A roof that only a building outside of the window names is drawn, and goes with all others when roofs are hidden.</summary>
    [Theory]
    [InlineData("roof-alone")]
    [InlineData("roof-border")]
    [InlineData("roof-lost")]
    [InlineData("roof-across")]
    [InlineData("roof-thrice")]
    [InlineData("roof-linked")]
    public void RoofNamedFromOutside_IsPreparedOnceAndFollowsTheRoofMode(string map)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var (_, doc, windows) = MapPlacementCellTraceTests.RoofMaps(root).Single(m => m.Name == map);
        var closure = MapAssetClosure.Load(doc.NativeAssets, new MapScenesUnionAssets(root));
        using var documents = MapDocumentSource.FromDocument(doc);
        var scene = MapSceneSource.Capture(documents, closure).Source!.Acquire(windows[0].Scope).Scene!;
        ModelVertex Corner(Vector3 at) => new() { Position = at, Normal = Vector3.UnitZ, Color = Vector4.One };
        var mesh = new GltfMesh([Corner(Vector3.Zero), Corner(Vector3.UnitX), Corner(Vector3.UnitY)], [0, 1, 2]);
        using var assets = MapRenderAssets.Borrow(closure, closure.Assets.Select(a =>
            new MapRenderAsset(a.Id, [new MapRenderLod(0, a.MeshResourceId, [new GltfMeshPart(mesh, default)])], a)));
        float x = (float)scene.Transforms["Placement:door"].X;
        Assert.DoesNotContain("Placement:leaf", scene.Transforms.Keys);

        foreach (float merged in new[] { 0f, 30f })
        {
            MapPlacementLayer Layer(string id, string asset, float hlod) => new(id, new HashSet<string> { asset }, [], 0, 256, hlod, 0, 0, true);
            var policy = new MapPlacementPolicy([Layer("props", "tree", 30), Layer("landscape", "ordinary-tree", merged)], 256);
            using var batch = NativeMapPlacements.Prepare(scene, assets, policy, MapPlacementRouting.Create(scene, policy, new HashSet<string>()).Routing!);
            var evaluation = MapRoofEvaluationBuffer.Prepare(scene).Buffer!;
            var indices = evaluation.Roofs.Select((r, i) => (r.RoofPlacementId, i)).ToDictionary(r => r.RoofPlacementId, r => r.i);
            Assert.Contains("door", indices);
            foreach (MapRoofMode mode in new[] { MapRoofMode.AlwaysVisible, MapRoofMode.AlwaysHidden })
            {
                var frame = NativeMapPlacementTests.Frame with { RoofMode = mode, Focus = new(WorldFrame.Origin, new(x, 0, 0)) };
                evaluation.Evaluate(frame.Observer, mode);
                var sink = new MapDrawRecorder();
                batch.Register(NativeMapPlacementTests.Stamp, sink);
                batch.Record(frame, sink);
                batch.RecordRoofs(frame, evaluation, indices, sink);
                var draw = Assert.Single(sink.Snapshot().Draws, d => d.Resource.Key.OwnerId == "door");
                Assert.Equal(MapRenderKind.Roof, draw.Resource.Key.Kind);
                Assert.Equal(mode == MapRoofMode.AlwaysVisible, draw.Channels.HasFlag(MapDrawChannels.Colour));
            }
        }
    }

    [Fact]
    public void AnimatedRoof_IsNamedOnTheTransitionThatRefusesTheWindow()
    {
        using var fixture = NativePresentationFixtures.Create();
        var scheduler = new ResidencyScheduler();
        var state = fixture.State(NativePresentationFixtures.Scope);
        var policy = state.Policy;
        using var residency = new MapRenderResidency(state with
        {
            Policy = new(policy.Placements, new HashSet<string> { "roof" }, policy.Foliage, policy.Water, [], policy.TerrainMaterials),
        }, new ResidencyDevice(), null, scheduler);
        for (int i = 0; i < 16 && residency.Update().Transition.Status == MapSceneStatus.Incomplete; i++) scheduler.RunAll();
        var refused = residency.CurrentTransition;
        Assert.Equal((MapSceneStatus.Invalid, "roof-a", "roof"), (refused.Status, refused.RoofPlacementId, refused.RoofAssetId));
    }
}
