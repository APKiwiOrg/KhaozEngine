using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.Render3D;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Profile cover read from the published world, against the managed build over the live document.</summary>
public sealed class TileCoverNativeTests
{
    static readonly RegionCoord Middle = new(1, 1);

    [Theory]
    [InlineData(true, -1, -1, false)]
    [InlineData(false, -1, -1, false)]
    // Neighbours that the world never had.
    [InlineData(true, 0, 0, false)]
    // Neighbours that are known and unloaded.
    [InlineData(true, -1, -1, true)]
    public void Native_cover_rows_are_the_managed_ones(bool smoothNormals, int rx, int rz, bool unloadNeighbours)
    {
        using var tmp = new TempDir();
        var (document, catalogs) = TileCoverTestWorld.Create();
        if (unloadNeighbours)
        {
            document.Id = "cover";
            TileWorldFile.Save(document, tmp.Path);
            TileWorldSource source = TileWorldSource.Open(tmp.Path);
            source.EnsureLoaded(new TileRect(-128, -128, 192, 192));
            Assert.True(source.Unload(new RegionCoord(-2, -1)));
            Assert.True(source.Unload(new RegionCoord(0, -1)));
            document = source.Document;
        }

        var region = new RegionCoord(rx, rz);
        IReadOnlyList<GroundCoverInstance> expected = TileCoverBuildInput.Generate(document, catalogs, region,
            smoothNormals, document.FoliageLayers);
        TileCoverRowsInput job = Assert.IsType<TileCoverRowsInput>(
            TileCoverRowsInput.Take(document, catalogs, region, smoothNormals));
        IReadOnlyList<GroundCoverInstance> actual = job.Build();
        job.Release();

        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++) AssertSame(expected[i], actual[i]);
    }

    [Fact]
    public void A_native_batch_numbers_and_bounds_its_rows_like_a_copy_of_them()
    {
        var (document, catalogs) = TileCoverTestWorld.Create();
        TileFoliageLayer lower = TileCoverTestWorld.Layer("lower", 0, 4.25f);
        document.RemoveFoliageLayer("lower");
        document.RemoveFoliageLayer("upper");
        document.SetFoliageLayer(new TileFoliageLayer("again", 0, lower.OriginX, lower.OriginZ, lower.CellSize, lower.Width,
            lower.Height, lower.Density.ToArray(), 41, lower.Spacing, 1f, 1f, 0f,
            [new TileFoliageArchetype("spare", 1e-9f), new TileFoliageArchetype("aspen", 0.1f), new TileFoliageArchetype("lower", 1f)],
            [1], true, true, 4.25f, 2f));
        document.SetFoliageLayer(lower);
        document.SetFoliageLayer(TileCoverTestWorld.Layer("upper", 1, 4.25f));
        TileCoverRowsInput job = Assert.IsType<TileCoverRowsInput>(
            TileCoverRowsInput.Take(document, catalogs, TileCoverTestWorld.Region, smoothNormals: true));
        GroundCoverBatch batch;
        try { batch = Assert.IsType<GroundCoverBatch>(job.Build()); }
        finally { job.Release(); }

        // By first use, which is neither the order of the layer nor of the alphabet.
        var copy = new GroundCoverBatch(batch);
        Assert.Equal(["lower", "aspen", "upper"], Enumerable.Range(0, batch.ModelCount).Select(batch.ModelId));
        Assert.Equal(["lower", "aspen", "upper"], Enumerable.Range(0, copy.ModelCount).Select(copy.ModelId));
        Assert.Equal(Enumerable.Range(0, copy.Count).Select(copy.ModelIndex),
            Enumerable.Range(0, batch.Count).Select(batch.ModelIndex));
        for (int first = 0; first < batch.Count; first += GroundCoverBatch.RangeSize)
        {
            Vector3[] range = batch.Skip(first).Take(GroundCoverBatch.RangeSize).Select(row => row.Position).ToArray();
            float west = range.Min(at => at.X), east = range.Max(at => at.X);
            float south = range.Min(at => at.Z), north = range.Max(at => at.Z);
            foreach (Vector3 focus in new[]
            {
                new Vector3(west, 0f, south), new Vector3(east, 0f, north),
                new Vector3(MathF.BitDecrement(west), 0f, south), new Vector3(MathF.BitIncrement(east), 0f, north),
                new Vector3(west, 0f, MathF.BitDecrement(south)), new Vector3(east, 0f, MathF.BitIncrement(north)),
            })
                Assert.Equal(copy.SkipOutside(first, focus, 0f), batch.SkipOutside(first, focus, 0f));
            Assert.Equal(first, batch.SkipOutside(first, new Vector3(west, 0f, south), 0f));
            Assert.NotEqual(first, batch.SkipOutside(first, new Vector3(MathF.BitIncrement(east), 0f, north), 0f));
        }
    }

    [Fact]
    public void A_rebuild_with_the_same_rows_keeps_the_cover_it_shows()
    {
        using var tmp = new TempDir();
        TileWorldDocument doc = Meadow(tmp);
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        using TileWorldView view = ProfileFixture.CreateView(scene, doc, dispatcher, new ProfileBuildWitness());
        var taken = new List<TileCoverRowsInput>();
        view.CoverTaken = taken.Add;
        view.LoadRegion(Middle, TileRegionResidencyState.Gameplay);
        Settle(view, dispatcher, scene);
        IReadOnlyList<GroundCoverInstance> shown = view.CoverIn(Middle);
        Assert.NotEmpty(shown);
        // A build that ran and applied gave its lease back.
        Assert.Throws<ObjectDisposedException>(() => Assert.Single(taken).Lease.Token);

        view.MarkDirty(Middle, 0);
        view.Flush();
        Settle(view, dispatcher, scene);
        Assert.Same(shown, view.CoverIn(Middle));

        for (int i = 0; i < 8; i++)
            doc.AddObject("tree", Middle.OriginX + 4 + i * 7, Middle.OriginZ + 20, 0, 0);
        view.MarkDirty(Middle.Rect, 0);
        view.Flush();
        Settle(view, dispatcher, scene);
        Assert.NotSame(shown, view.CoverIn(Middle));
    }

    [Fact]
    public void A_region_deleted_while_it_is_loaded_loses_its_cover()
    {
        using var tmp = new TempDir();
        TileWorldDocument doc = Meadow(tmp);
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        using TileWorldView view = ProfileFixture.CreateView(scene, doc, dispatcher, new ProfileBuildWitness());
        view.LoadRegion(Middle, TileRegionResidencyState.Gameplay);
        Settle(view, dispatcher, scene);
        Assert.NotEmpty(view.CoverIn(Middle));

        Assert.True(doc.DeleteRegion(Middle));
        view.MarkDirty(Middle.Rect, 0);
        Settle(view, dispatcher, scene);

        Assert.Empty(view.CoverIn(Middle));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cover_whose_policy_changed_during_its_build_still_lands(bool capture)
    {
        using var tmp = new TempDir();
        using var host = new MotionTestScene();
        var motion = new Dictionary<string, FoliageMotionProfile> { ["bush"] = new(.3f, .15f, .4f, .035f) };
        var options = new TileWorldViewOptions
        {
            GroundCover = new GroundCoverRenderOptions
            {
                UseGpuBatches = true,
                FadeMode = GroundCoverFadeMode.HeightScale,
                MotionProfiles = motion,
            },
        };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = new TileWorldView(new Scene3DTileWorldScene(host.Scene), Meadow(tmp),
            TileRenderTestData.Catalogs, new GreyboxMeshResolver(), options, ProfileFixture.QueueOptions, dispatcher);
        view.LoadRegion(Middle, TileRegionResidencyState.Gameplay);
        dispatcher.RunAll();
        motion["bush"] = new(.6f, .15f, .4f, .035f);

        // The plants are finished, so neither a capture nor the next frame waits for another build.
        if (capture) view.SettleForCapture(Middle, ProfileFixture.Focus(Middle));
        else view.Draw(ProfileFixture.Focus(Middle));

        Assert.NotEmpty(view.CoverIn(Middle));
    }

    static TileWorldDocument Meadow(TempDir tmp)
    {
        TileWorldDocument doc = TileWorldFile.Load(TileRenderTestData.SaveGrid(tmp, 3, 3));
        doc.SetFoliageLayer(ProfileFixture.Meadow(3, 3));
        return doc;
    }

    static void Settle(TileWorldView view, ManualTileBuildDispatcher dispatcher, RecordingTileWorldScene scene)
    {
        for (int frame = 0; frame < 256; frame++)
        {
            dispatcher.RunAll();
            scene.ClearFrame();
            view.Draw(ProfileFixture.Focus(Middle));
            if (dispatcher.PendingCount == 0 && view.TrackedProfileBuilds == 0 && view.PendingRebuilds == 0) return;
        }
        throw new InvalidOperationException($"the profile queue did not settle, {view.TrackedProfileBuilds} tracked.");
    }

    /// <summary>Every value has the same bits, except the six of the rotation and scale, which may differ by four
    /// units in the last place of the scale.</summary>
    static void AssertSame(in GroundCoverInstance expected, in GroundCoverInstance actual)
    {
        Assert.Equal(expected.ModelId, actual.ModelId);
        Assert.Equal(expected.Position, actual.Position);
        Assert.Equal(expected.ThinningRank, actual.ThinningRank);
        ReadOnlySpan<float> want = Values(expected.Transform), got = Values(actual.Transform);
        float scale = expected.Transform.M22;
        float tolerance = 4f * (MathF.BitIncrement(scale) - scale);
        for (int i = 0; i < want.Length; i++)
        {
            bool turned = i is 0 or 1 or 2 or 8 or 9 or 10;
            if (turned) Assert.InRange(got[i], want[i] - tolerance, want[i] + tolerance);
            else Assert.Equal(BitConverter.SingleToInt32Bits(want[i]), BitConverter.SingleToInt32Bits(got[i]));
        }
    }

    static float[] Values(Matrix4x4 matrix) =>
        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref matrix, 1)).ToArray();
}
