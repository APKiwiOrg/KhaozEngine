using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Water_leaves_compile_full_cell_geometry_before_draw_selection()
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "river");
        var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapScenesStorage.ReadAssets(folder, document);
        var trace = new StringBuilder();
        foreach (string storage in new[] { "whole", "tiled" })
        {
            using var source = Open(folder, document, storage);
            var map = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets).Source);
            var scope = Scope(-1.75f, -1.75f, 1.75f, 1.75f);
            foreach (double padding in new[] { 0.0, 0.5 })
            {
                var parent = Assert.IsType<MapScopedScene>(map.Acquire(scope with { MotionPaddingMetres = padding }).Scene);
                var limits = new MapWaterCompileLimits();
                try
                {
                    using var result = MapWaterScopedCompiler.Compile(parent, 2, limits, reuseDependencies: false);
                    Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
                    Assert.NotEmpty(result.AcquiredCells);
                    var water = Assert.IsType<MapWaterSet>(parent.Water);
                    var body = Assert.Single(water.Bodies);
                    var resolved = MapEffectiveWater.Resolve(parent.SurfaceView, body);
                    var parts = Enumerable.Range(0, resolved.Domain.Pieces.Count)
                        .SelectMany(i => resolved.Domain.ConvexParts(i, new MapWaterWorkBudget())).ToArray();
                    var leaves = result.AcquiredCells
                        .DistinctBy(c => (c.Key.StorageOwner, c.Key.X, c.Key.Z)).ToArray();
                    Row(trace, "plan", storage, padding, result.CandidateCells, leaves.Length);
                    var admission = new MapSceneAdmission(map.Data.Limits);
                    using (admission.Enter())
                    foreach (var leaf in leaves)
                    {
                        var box = leaf.CellBounds;
                        var lo = new MapWideXz(MapWideRational.FromDouble(box.MinX), MapWideRational.FromDouble(box.MinZ));
                        var hi = new MapWideXz(MapWideRational.FromDouble(box.MaxX), MapWideRational.FromDouble(box.MaxZ));
                        var rings = parts.Select(p => MapWaterPolygons.ClipToRect(p, lo, hi))
                            .Where(r => r.Count != 0).Select(r => r.ToArray()).ToArray();
                        var domain = new MapWaterDomain(rings, Enumerable.Repeat("canonical cell", rings.Length).ToArray());
                        var request = Scope((float)box.MinX, (float)box.MinZ, (float)box.MaxX, (float)box.MaxZ) with
                        {
                            DrawBounds = new(box.MinX, -float.MaxValue, box.MinZ, box.MaxX, float.MaxValue, box.MaxZ),
                            Channels = MapSceneChannels.Water,
                        };
                        var dependency = Assert.IsType<MapScopedScene>(parent.AcquireDependencies(request).Scene);
                        try
                        {
                            var compiled = MapWaterCompiler.CompileCell(dependency.SurfaceView, water, body,
                                resolved with { Domain = domain }, limits);
                            Assert.Equal(MapWaterCompileStatus.Complete, compiled.Status);
                            var work = compiled.Work;
                            Row(trace, "leaf", leaf.Key.StorageOwner.X, leaf.Key.StorageOwner.Z, leaf.Key.X, leaf.Key.Z,
                                dependency.Witness.ScopeDigest, compiled.Digest, work.PairChecks, work.BoundReads,
                                work.Triangles, compiled.Regions.Count);
                        }
                        finally { dependency.PreparationOwnership?.Dispose(); }
                    }
                    Row(trace, "admission", admission.PatchScopes, admission.PreparedFaces, admission.AdmittedResources.Count);
                    if (padding == 0)
                    {
                        using var capped = MapWaterScopedCompiler.Compile(parent, 2, new(MaxPairChecks: 1),
                            reuseDependencies: false);
                        Assert.Equal(MapSceneStatus.CapacityExceeded, capped.Status);
                        Assert.Empty(capped.AcquiredCells);
                        var capacity = Assert.IsType<MapSceneCapacity>(capped.Capacity);
                        Row(trace, "refusal", storage, capacity.LimitName, capacity.Requested, capacity.Allowance,
                            capped.CandidateCells, capped.PairChecks);
                    }
                }
                finally { parent.PreparationOwnership?.Dispose(); }
            }
        }
        Compare("water-cell-leaves.tsv", trace);
    }
}
