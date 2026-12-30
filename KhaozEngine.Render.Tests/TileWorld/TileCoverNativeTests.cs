using System;
using System.Collections.Generic;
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

    public enum End { Applied, Replaced, Unloaded, Disposed }

    [Theory]
    [InlineData(End.Applied)]
    [InlineData(End.Replaced)]
    [InlineData(End.Unloaded)]
    [InlineData(End.Disposed)]
    public void A_cover_build_gives_its_lease_back_however_it_ends(End end)
    {
        using var tmp = new TempDir();
        TileWorldDocument doc = Meadow(tmp);
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldView view = ProfileFixture.CreateView(scene, doc, dispatcher, new ProfileBuildWitness());
        var taken = new List<TileCoverRowsInput>();
        view.CoverTaken = taken.Add;
        view.LoadRegion(Middle, TileRegionResidencyState.Gameplay);
        TileRendererLease first = Assert.Single(taken).Lease;
        Assert.NotEqual(0UL, first.Token);

        if (end == End.Replaced)
        {
            view.MarkDirty(Middle, 0);
            view.Flush();
        }
        if (end == End.Unloaded) view.UnloadRegion(Middle);
        if (end == End.Disposed) view.Dispose();
        else Settle(view, dispatcher, scene);

        Assert.All(taken, job => Assert.Throws<ObjectDisposedException>(() => job.Lease.Token));
        view.Dispose();
    }

    [Fact]
    public void A_rebuild_with_the_same_rows_keeps_the_cover_it_shows()
    {
        using var tmp = new TempDir();
        TileWorldDocument doc = Meadow(tmp);
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        using TileWorldView view = ProfileFixture.CreateView(scene, doc, dispatcher, new ProfileBuildWitness());
        view.LoadRegion(Middle, TileRegionResidencyState.Gameplay);
        Settle(view, dispatcher, scene);
        IReadOnlyList<GroundCoverInstance> shown = view.CoverIn(Middle);
        Assert.NotEmpty(shown);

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
    public void A_finished_batch_that_went_stale_is_built_again_and_not_shown()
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

        view.Draw(ProfileFixture.Focus(Middle));
        Assert.Empty(view.CoverIn(Middle));

        for (int frame = 0; frame < 64 && view.CoverIn(Middle).Count == 0; frame++)
        {
            dispatcher.RunAll();
            view.Draw(ProfileFixture.Focus(Middle));
        }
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
