using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Trait("Issue", "2318")]
public sealed class NativeMapTerrainFeatherReuseTests
{
    [Fact]
    public void DoublingTheSteppedOutline_KeepsTheFirstPartWorkAndIndexesEachEdgeOnce()
    {
        const int shortLength = 128, longLength = 256;
        using var shortStrip = new SteppedStrip(63, shortLength);
        var shorter = shortStrip.Prepare();
        using var longStrip = new SteppedStrip(63, longLength);
        var longer = longStrip.Prepare();

        Assert.Equal(shorter.Parts[0], longer.Parts[0]);
        Assert.Equal(2 * shortLength + 2, shorter.IndexEdges);
        Assert.Equal(2 * longLength + 2, longer.IndexEdges);
        var fullFirst = longStrip.Prepare(fullParts: 1);
        Assert.Equal(fullFirst.Parts[0].Samples, longer.Parts[0].Samples);
        Assert.True(longer.Parts[0].Distances < fullFirst.Parts[0].Distances);
        Assert.StartsWith("patch/0/0/", longer.Resources[0].Reference.Key.PartId, StringComparison.Ordinal);
        AssertMesh(fullFirst.Resources[0], longer.Resources[0]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(63, true)]
    public void RequiredPeakAllowance_AcceptsTheStripAndReleasesOptionalWorkspace(int start, bool fitsFirstPart)
    {
        using var strip = new SteppedStrip(start, 9);
        var full = strip.Prepare(fullParts: int.MaxValue);
        var tight = strip.Prepare(allowance: full.Peak);

        Assert.Equal(full.Peak, tight.Peak);
        Assert.Equal(full.PreparationCharge, tight.PreparationCharge);
        Assert.Equal(full.Parts.Length, tight.Parts.Length);
        Assert.Equal(full.Resources.Length, tight.Resources.Length);
        if (fitsFirstPart)
        {
            Assert.Equal(2, tight.Parts.Length);
            Assert.Equal(full.Parts[0].Samples, tight.Parts[0].Samples);
            Assert.True(tight.Parts[0].Distances < full.Parts[0].Distances);
            Assert.Equal(full.Parts[1], tight.Parts[1]);
        }
        else
        {
            Assert.Equal(Assert.Single(full.Parts), Assert.Single(tight.Parts));
        }
        foreach (var (before, after) in full.Resources.Zip(tight.Resources)) AssertMesh(before, after);
    }

    [Fact]
    public void FeatherEdgeAllowanceCarriesIndexedChecksIntoTheNextMeshPart()
    {
        using var strip = new SteppedStrip(63, 56);
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 512 * 1024 * 1024));
        using var entered = admission.Enter();
        var work = new MapTerrainFeatherIndex.Work
        {
            PartBuiltForTests = completed => completed.FullOutlineForTests = true,
        };
        using var observed = work.ObserveForTests();

        var refusal = Assert.Throws<MapRenderAssetRefusal>(() => strip.PrepareBatch());

        Assert.True(work.FullOutlineForTests);
        Assert.True(work.IndexEdges > 0);
        Assert.Equal(MapRenderAssetStatus.CapacityExceeded, refusal.Status);
        Assert.Equal(new MapSceneCapacity("MaxTerrainFeatherEdgeChecks", work.Distances + work.IndexEdges, 2_097_152), refusal.Capacity);
        Assert.Equal(0, admission.RetainedBytes);
    }

    static void AssertMesh(MapPreparedResource expected, MapPreparedResource actual)
    {
        Assert.Equal(expected.Reference, actual.Reference);
        Assert.Equal(expected.PayloadDigest, actual.PayloadDigest);
        NativeMapTerrainFeatherIndexTests.AssertMeshBits((MapTerrainResource)expected.Payload, (MapTerrainResource)actual.Payload);
    }

    sealed record Run(MapPreparedResource[] Resources, (long Samples, long Distances)[] Parts,
        long IndexEdges, long Peak, long PreparationCharge);

    sealed class SteppedStrip : IDisposable
    {
        readonly NativeSceneFixture _fixture;
        readonly MapScopedScene _scene;
        readonly MapPreparedInputLease _input;

        internal SteppedStrip(int start, int length)
        {
            var (closure, ids) = NativeRenderAssetFixtures.TexturelessMaterials(2);
            _fixture = NativeSceneFixtures.Create("terrain-feather") with { Assets = closure };
            _fixture.Document.NativeAssets = closure.Roots.ToList();
            var surfaces = _fixture.Document.Surfaces;
            var cell = surfaces.Patches[new("ground", 0, 0)].Cells[0];
            surfaces.Patches.Clear();
            int end = start + length;
            for (int x = start; x < end;)
            {
                int local = x % MapPatchKey.SlotCells;
                int width = Math.Min(MapPatchKey.SlotCells - local, end - x);
                var patch = new MapSurfacePatch
                {
                    Key = new("ground", x / MapPatchKey.SlotCells, 0), CellMinX = local, Width = width, Depth = 2,
                    Heights = Enumerable.Repeat(125, 3 * (width + 1)).ToArray(),
                    Cells = Enumerable.Repeat(cell, 2 * width).ToArray(),
                    Presence = new ulong[(2 * width + 63) / 64],
                };
                for (int column = 0; column < width; column++)
                {
                    patch.SetPresent(column, 0, true);
                    patch.SetPresent(column, 1, (x + column - start) % 2 == 1);
                }
                surfaces.Patches.Add(patch.Key, patch);
                x += width;
            }
            var surface = Assert.Single(surfaces.Refs);
            surfaces.Refs[0] = surface with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface,
                    surfaces.Patches.Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p.Value)))),
            };
            var scope = new MapSceneScope(new(WorldFrame.Origin, new(start - 1, -3), new(end + 1, 1),
                null, null, Enum.GetValues<MapSurfaceRole>(), null, new()), new(start - 1, -1, -3, end + 1, 3, 1), MapSceneChannels.Terrain);
            _scene = Assert.IsType<MapScopedScene>(NativeSceneFixtures.Open(_fixture, tiled: false).Acquire(scope).Scene);
            var proofs = MapRenderExtentValidator.Validate(closure, [], new(new())).Proofs!;
            _input = MapPreparedInputLease.LoadSelected(closure, [], ids, proofs, new(new())).Input!;
        }

        internal Run Prepare(int fullParts = 0, long allowance = 512 * 1024 * 1024)
        {
            var admission = new MapSceneAdmission(new(MaxPreparedBytes: allowance));
            using var entered = admission.Enter();
            var parts = new List<(long Samples, long Distances)>();
            long samples = 0, distances = 0;
            var work = new MapTerrainFeatherIndex.Work { FullOutlineForTests = fullParts > 0, PartBuiltForTests = PartBuilt };
            using var observed = work.ObserveForTests();
            Run result;
            using (var batch = PrepareBatch())
            {
                Assert.Equal(0, admission.WorkspaceBytes);
                var recorder = new MapDrawRecorder();
                batch.Register(new("closure", "source", "scope", "policy", 7), recorder);
                result = new(recorder.Snapshot().Resources.ToArray(), parts.ToArray(), work.IndexEdges, admission.PeakBytes,
                    batch.PreparationChargeBytes);
            }
            Assert.Equal(0, admission.RetainedBytes);
            return result;

            void PartBuilt(MapTerrainFeatherIndex.Work observedWork)
            {
                parts.Add((observedWork.Samples - samples, observedWork.Distances - distances));
                samples = observedWork.Samples;
                distances = observedWork.Distances;
                observedWork.FullOutlineForTests = parts.Count < fullParts;
            }
        }

        internal MapTerrainRenderBatch PrepareBatch() =>
            NativeMapTerrain.Prepare(_scene, _input, new Dictionary<ushort, string> { [10] = "mat-0", [11] = "mat-1" });

        public void Dispose()
        {
            _input.Dispose();
            _fixture.Dispose();
        }
    }
}
