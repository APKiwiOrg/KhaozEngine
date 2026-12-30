using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Render3D;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileWorldInteriorCutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnEditThatChangesTheFieldPublishesOne(bool profileManaged)
    {
        using var rig = new Rig(profileManaged);
        rig.Complete();
        int builds = rig.Builds, publications = rig.Scene.InteriorPublications.Count;
        InteriorHeightField field = Assert.IsType<InteriorHeightField>(rig.View.AppliedInteriorCut);
        rig.Doc.AddObject("tree", 20, 20, 0, 0);
        rig.Doc.SetUnderlay(10, 10, 0, 2);
        rig.Dirty();
        rig.Dirty();
        rig.Complete();
        Assert.Equal(++builds, rig.Builds);
        Assert.Equal(publications, rig.Scene.InteriorPublications.Count);
        Assert.Same(field, rig.View.AppliedInteriorCut);

        rig.Doc.SetSettings(11, 10, 0, TileSettings.Indoors);
        rig.Dirty();
        rig.Complete();
        Assert.Equal(++publications, rig.Scene.InteriorPublications.Count);
        rig.Doc.AddObject("diag_wall", 10, 10, 0, 0);
        rig.Dirty();
        rig.Complete();
        Assert.Equal(++publications, rig.Scene.InteriorPublications.Count);
        for (int z = 10; z <= 11; z++)
            for (int x = 11; x <= 12; x++) rig.Doc.SetCornerHeightCm(x, z, 0, -1);
        rig.Dirty();
        rig.Complete();
        Assert.Equal(++publications, rig.Scene.InteriorPublications.Count);
        Assert.Equal(-0.01f, rig.View.AppliedInteriorCut!.BaseY);
        // A live catalog edit counts too: without its wall kind the excluded tile rejoins the room.
        rig.Catalogs.Archetype("diag_wall")!.CollisionKind = TileCollisionKind.None;
        rig.Dirty();
        rig.Complete();
        Assert.Equal(++publications, rig.Scene.InteriorPublications.Count);
    }

    [Fact]
    public void FocusControlsRecentre()
    {
        using var rig = new Rig();
        rig.Complete();
        InteriorHeightField original = Assert.IsType<InteriorHeightField>(rig.View.AppliedInteriorCut);
        rig.View.Observer = new TileCoord(1000, 1000, 0);
        rig.View.Draw(new Vector3(63.999f, 0f, 0f));
        Assert.Equal(0, rig.Dispatcher.PendingCount);
        rig.View.Draw(new Vector3(64f, 0f, 0f));
        Assert.Equal(1, rig.Dispatcher.PendingCount);
        Assert.Same(original, rig.View.AppliedInteriorCut);
        rig.Complete(new Vector3(64f, 0f, 0f));
        Assert.Equal(new Vector2(-192f, -256f), rig.View.AppliedInteriorCut!.Window.Min);
        InteriorHeightField shifted = rig.View.AppliedInteriorCut;
        Assert.Equal(original.BaseY, shifted.BaseY);
        Assert.Equal(original.StepY, shifted.StepY);
        for (int z = 0; z < original.Window.Cells; z++)
            Assert.True(original.Texels.Span.Slice((z * 2048 + 256) * 4, 1792 * 4)
                .SequenceEqual(shifted.Texels.Span.Slice(z * 2048 * 4, 1792 * 4)));
    }

    [Fact]
    public void AppliedFieldAndPicksSharePublication()
    {
        using var rig = new Rig();
        rig.View.Draw(Vector3.Zero);
        Assert.Null(rig.View.AppliedInteriorCut);
        Assert.Empty(rig.Meshes.Threads);
        int viewThread = Environment.CurrentManagedThreadId;
        InteriorTestWorker.Run(rig.Dispatcher);
        Assert.Null(rig.View.AppliedInteriorCut);
        Assert.All(rig.Meshes.Threads, thread => Assert.NotEqual(viewThread, thread));
        Assert.NotEmpty(rig.Meshes.Threads);
        rig.Scene.OnInteriorPublication = field => Assert.Same(field, rig.View.AppliedInteriorCut);
        rig.View.Draw(Vector3.Zero);
        Assert.Same(rig.Scene.InteriorCut, rig.View.AppliedInteriorCut);
        Assert.True(rig.View.AppliedInteriorCut!.Contains(new Vector3(10.5f, 1f, -10.5f)));
        Assert.Single(rig.Logs, line => line.Contains("interior.roof-mesh", StringComparison.Ordinal));
        rig.View.Draw(new Vector3(64f, 0f, 0f));
        rig.Complete(new Vector3(64f, 0f, 0f));
        Assert.Single(rig.Logs, line => line.Contains("interior.roof-mesh", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("reader")]
    [InlineData("layers")]
    [InlineData("replace")]
    [InlineData("dispose")]
    public void StaleInteriorResultsNeverApply(string change)
    {
        using var rig = new Rig();
        rig.View.Draw(Vector3.Zero);
        if (change == "reader") rig.View.InteriorMeshes = null;
        if (change == "layers") rig.Options.PropLayers = [];
        if (change == "replace") rig.View.InteriorMeshes = new InteriorTestMeshes();
        if (change == "dispose") rig.View.Dispose();
        else rig.View.Draw(Vector3.Zero);
        InteriorTestWorker.Run(rig.Dispatcher);
        if (change != "dispose") rig.View.Draw(Vector3.Zero);
        Assert.Null(rig.Scene.InteriorCut);
        Assert.Null(rig.View.AppliedInteriorCut);
    }

    [Fact]
    public void NewerRequestsReplaceTheQueuedWindowAndNeverRunConcurrently()
    {
        using var rig = new Rig();
        rig.View.Draw(Vector3.Zero);
        rig.View.Draw(new Vector3(64f, 0f, 0f));
        rig.View.Draw(new Vector3(128f, 0f, 0f));
        Assert.Equal(1, rig.Dispatcher.PendingCount);
        InteriorTestWorker.Run(rig.Dispatcher);
        rig.View.Draw(new Vector3(128f, 0f, 0f));
        Assert.Null(rig.View.AppliedInteriorCut);
        Assert.Equal(1, rig.Dispatcher.PendingCount);
        rig.Complete(new Vector3(128f, 0f, 0f));
        Assert.Equal(2, rig.Builds);
        Assert.Equal(new Vector2(-128f, -256f), rig.View.AppliedInteriorCut!.Window.Min);
    }

    [Fact]
    public void WindowUsesMetresAtNonQuarterTilePitch()
    {
        using var rig = new Rig(tileSize: 1.2f);
        rig.Complete();
        InteriorWindow window = rig.View.AppliedInteriorCut!.Window;
        Assert.Equal(2134, window.Cells);
        Assert.Equal(0.24f, window.CellSize);
        Assert.InRange(window.Cells * window.CellSize, 512f, 512.24f);
    }

    [Fact]
    public void CappedWindowAndSourceIssuesLogOnce()
    {
        using var rig = new Rig(tileSize: 0.1f);
        rig.Doc.PlaneHeight = 1000f;
        rig.Doc.SetSettings(20, 20, 3, TileSettings.Indoors);
        rig.Complete();
        Assert.Equal(4096, rig.View.AppliedInteriorCut!.Window.Cells);
        Assert.True(rig.View.AppliedInteriorCut.StepY > 0.01f);
        rig.View.Draw(new Vector3(64f, 0f, 0f));
        rig.Complete(new Vector3(64f, 0f, 0f));
        Assert.Single(rig.Logs, line => line.Contains("interior.window", StringComparison.Ordinal));
        Assert.Contains("409.6", rig.Logs.Single(line => line.Contains("interior.window", StringComparison.Ordinal)));
        Assert.Single(rig.Logs, line => line.Contains("interior.step", StringComparison.Ordinal));
        Assert.Single(rig.Logs, line => line.Contains("interior.roof-mesh", StringComparison.Ordinal));
    }

    [Fact]
    public void LowerBuildingOutsideWindowChangesTheSourceEncoding()
    {
        using var rig = new Rig();
        rig.Complete();
        Assert.Equal(0f, rig.View.AppliedInteriorCut!.BaseY);
        var distant = new RegionCoord(10, 0);
        rig.Doc.GetOrCreateRegion(distant);
        rig.Doc.SetSettings(650, 10, 0, TileSettings.Indoors);
        for (int z = 10; z <= 11; z++)
            for (int x = 650; x <= 651; x++) rig.Doc.SetCornerHeightCm(x, z, 0, -500);
        rig.View.MarkDirty(distant, 0);
        rig.Complete();
        Assert.Equal(-5f, rig.View.AppliedInteriorCut!.BaseY);
        Assert.True(rig.View.AppliedInteriorCut.Contains(new Vector3(10.5f, 1f, -10.5f)));
        rig.Doc.RemoveRegion(distant);
        rig.View.UnloadRegion(distant);
        rig.Complete();
        Assert.Equal(0f, rig.View.AppliedInteriorCut.BaseY);
    }

    [Fact]
    public void AdjacentCornerAndWallDependenciesChangeTheField()
    {
        using var rig = new Rig();
        rig.Doc.GetOrCreateRegion(new RegionCoord(1, 0));
        rig.Doc.SetSettings(63, 10, 0, TileSettings.Indoors);
        rig.Doc.AddObject("wall", 63, 10, 0, 0);
        rig.Complete();
        InteriorHeightField walled = rig.View.AppliedInteriorCut!;
        rig.Doc.AddObject("wall", 64, 10, 0, 0);
        rig.View.MarkDirty(new RegionCoord(1, 0), 0);
        rig.Complete();
        InteriorHeightField closed = rig.View.AppliedInteriorCut!;
        Assert.NotSame(walled, closed);
        Assert.True(closed.Contains(new Vector3(63.5f, 1f, -10.5f)));
        Assert.False(walled.Contains(new Vector3(63.5f, 1f, -10.5f)));
        rig.Doc.SetCornerHeightCm(64, 10, 0, -100);
        rig.View.MarkDirty(new RegionCoord(1, 0), 0);
        rig.Complete();
        Assert.True(rig.View.AppliedInteriorCut!.Contains(new Vector3(63.5f, -0.5f, -10.5f)));
    }

    [Fact]
    public void AWorldEditedInEveryFrameShowsItsCutInSteps()
    {
        using var rig = new Rig();
        rig.Complete();
        int publications = rig.Scene.InteriorPublications.Count;
        for (short frame = 1; frame <= 4; frame++)
        {
            rig.Doc.SetCornerHeightCm(10, 10, 0, (short)(-10 * frame));
            rig.Dirty();
            rig.View.Draw(Vector3.Zero);
            InteriorTestWorker.Run(rig.Dispatcher);
        }
        Assert.True(rig.Scene.InteriorPublications.Count > publications);
        rig.Complete();
        Assert.Equal(rig.Doc.CornerHeight(10, 10, 0), rig.View.AppliedInteriorCut!.BaseY);
    }

    [Fact]
    public void ACaptureShowsTheNewestWorldWhileABuildIsUnderWay()
    {
        using var rig = new Rig();
        rig.View.Draw(Vector3.Zero);
        rig.Doc.SetSettings(10, 10, 0, TileSettings.None);
        rig.Dirty();
        rig.View.SettleForCapture(default, Vector3.Zero);
        Assert.False(rig.View.AppliedInteriorCut!.Contains(new Vector3(10.5f, 1f, -10.5f)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedBuildIsTriedAgain(bool capture)
    {
        using var rig = new Rig();
        rig.Meshes.Failure = new InvalidOperationException("source failed");
        Assert.Throws<InvalidOperationException>(() => rig.Complete());
        rig.Meshes.Failure = null;
        // The world has not changed since, so only the failure asks for another build.
        if (capture) rig.View.SettleInteriorCutForCapture(Vector3.Zero);
        else
        {
            rig.Dirty();
            rig.Complete();
        }
        Assert.True(rig.View.AppliedInteriorCut!.Contains(new Vector3(10.5f, 1f, -10.5f)));
    }

    [Fact]
    public void ABuildReadsTheWorldOfItsRequest()
    {
        using var rig = new Rig();
        rig.Doc.AddObject("wall", 10, 10, 0, 0);
        rig.Doc.AddObject("wall", 11, 10, 0, 0);
        rig.Dirty();
        rig.View.Draw(Vector3.Zero);
        rig.Doc.SetSettings(10, 10, 0, TileSettings.None);
        // Read live, a diagonal wall would take the tile out of the room.
        rig.Catalogs.Archetype("wall")!.CollisionKind = TileCollisionKind.Diagonal;
        InteriorTestWorker.Run(rig.Dispatcher);
        rig.View.Draw(Vector3.Zero);
        Assert.True(rig.View.AppliedInteriorCut!.Contains(new Vector3(10.5f, 1f, -10.5f)));
        rig.Dirty();
        rig.Complete();
        Assert.False(rig.View.AppliedInteriorCut!.Contains(new Vector3(10.5f, 1f, -10.5f)));
    }

    [Theory]
    [InlineData("built")]
    [InlineData("replaced")]
    [InlineData("layers")]
    [InlineData("disposed")]
    [InlineData("throws")]
    [InlineData("unchanged")]
    public void EveryInteriorLeaseEnds(string how)
    {
        using var rig = new Rig();
        var leases = new List<TileRendererLease>();
        rig.View.InteriorLeaseTaken = leases.Add;
        if (how == "throws") rig.View.InteriorMeshes = new ThrowingMeshes();
        rig.View.Draw(Vector3.Zero);
        // Held until the build that owns it can no longer run.
        Assert.NotEqual(0UL, Assert.Single(leases).Token);

        if (how == "replaced") rig.View.Draw(new Vector3(64f, 0f, 0f));
        if (how == "layers") rig.Options.PropLayers = [];
        if (how == "layers") rig.View.Draw(Vector3.Zero);
        if (how == "disposed") rig.View.Dispose();
        InteriorTestWorker.Run(rig.Dispatcher);
        if (how == "throws") Assert.Throws<InvalidOperationException>(() => rig.View.Draw(Vector3.Zero));
        if (how == "replaced") rig.Complete(new Vector3(64f, 0f, 0f));
        if (how == "unchanged")
        {
            rig.View.Draw(Vector3.Zero);
            int builds = rig.Builds;
            // A mark without an edit keeps the number, so the frame only takes and ends a lease.
            rig.Dirty();
            rig.Complete();
            Assert.Equal(2, leases.Count);
            Assert.Equal(builds, rig.Builds);
        }

        Assert.All(leases, lease => Assert.Throws<ObjectDisposedException>(() => lease.Token));
    }

    [Fact]
    public void AWorldThatNeedsTheManagedCollectorDropsTheFieldAndSaysSoOnce()
    {
        using var rig = new Rig();
        rig.Complete();
        Assert.NotNull(rig.View.AppliedInteriorCut);
        rig.Doc.TileSize = 2000f;
        rig.Dirty();
        rig.Complete();
        Assert.Null(rig.View.AppliedInteriorCut);
        Assert.Null(rig.Scene.InteriorCut);
        rig.View.Draw(new Vector3(64f, 0f, 0f));
        rig.Complete(new Vector3(64f, 0f, 0f));
        Assert.Single(rig.Logs, line => line.StartsWith("interior.managed-only:", StringComparison.Ordinal));
        rig.Doc.TileSize = 1f;
        rig.Dirty();
        rig.Complete();
        Assert.NotNull(rig.View.AppliedInteriorCut);
    }

    [Fact]
    public void AnimatedFoliageStaysOnItsUncutPathBesideOptedInTrees()
    {
        using var rig = new Rig();
        rig.Doc.AddObject("tree", 10, 10, 0, 0);
        rig.Doc.AddObject("bush", 10, 10, 0, 0);
        rig.Options.AnimatedFoliageArchetypes = new HashSet<string> { "bush" };
        rig.Dirty();
        rig.Complete();
        Assert.Contains(rig.Scene.FoliageDraws, draw => draw.Drawn == 1);
        Assert.DoesNotContain(rig.View.CutArchetypeIds, id => id == "bush");
        Assert.True(rig.Scene.ClusterBuildRequests.Last(request => request.Key.LayerId == "trees").Layer.CutsInsideInteriors);
    }

    [Fact]
    public void CutArchetypeIdsTrackLayerChangesAndDisableClearsTheField()
    {
        using var rig = new Rig();
        rig.Complete();
        Assert.Equal(new[] { "tree" }, rig.View.CutArchetypeIds);
        rig.Options.PropLayers = [Trees() with { ArchetypeIds = new HashSet<string> { "bush" } }];
        rig.View.Draw(Vector3.Zero);
        Assert.Equal(new[] { "bush" }, rig.View.CutArchetypeIds);
        rig.Options.PropLayers = [Trees() with { CutInsideInteriors = false }];
        rig.View.Draw(Vector3.Zero);
        Assert.Empty(rig.View.CutArchetypeIds);
        Assert.Null(rig.View.AppliedInteriorCut);
        InteriorTestWorker.Run(rig.Dispatcher);
        rig.View.Draw(Vector3.Zero);
        Assert.Null(rig.Scene.InteriorCut);
    }

    [Fact]
    public void NullReaderOrNoOptInNeverBuilds()
    {
        using var rig = new Rig();
        rig.View.InteriorMeshes = null;
        rig.Complete();
        Assert.Equal(0, rig.Builds);
        rig.View.InteriorMeshes = rig.Meshes;
        rig.Options.PropLayers = [Trees() with { CutInsideInteriors = false }];
        rig.Complete();
        Assert.Equal(0, rig.Builds);
        rig.View.SettleForCapture(default);
        Assert.Equal(0, rig.Builds);
        Assert.Empty(rig.Meshes.Threads);
    }

    [Fact]
    public void SceneAdapterPublishesTheExactField()
    {
        using var scene = new MotionTestScene();
        ITileWorldScene adapter = new Scene3DTileWorldScene(scene.Scene);
        InteriorHeightField field = InteriorHeightFieldBuilder.Build([], new InteriorWindow(Vector2.Zero, 1f, 1),
            new InteriorEncoding(0f, 0.01f));
        adapter.SetInteriorCut(field);
        Assert.Same(field, scene.Scene.InteriorCut);
        adapter.SetInteriorCut(null);
        Assert.Null(scene.Scene.InteriorCut);
    }

    static TilePropLayerDefinition Trees() => new()
    {
        Id = "trees",
        ArchetypeIds = new HashSet<string> { "tree" },
        DrawRadius = 192f,
        LodDistance = 64f,
        CutInsideInteriors = true,
    };

    sealed class ThrowingMeshes : ITileMeshGeometry
    {
        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh,
            [NotNullWhen(false)] out string? error) => throw new InvalidOperationException("source failed");
    }

    sealed class Rig : IDisposable
    {
        public TileWorldDocument Doc { get; } = new();
        public TileWorldCatalogs Catalogs { get; } = TileWorldCatalogs.Greybox();
        public RecordingTileWorldScene Scene { get; } = new();
        public ManualTileBuildDispatcher Dispatcher { get; } = new();
        public InteriorTestMeshes Meshes { get; } = new();
        public List<string> Logs { get; } = new();
        public TileWorldViewOptions Options { get; }
        public TileWorldView View { get; }
        public int Builds { get; private set; }

        public Rig(bool profileManaged = false, float tileSize = 1f)
        {
            Doc.TileSize = tileSize;
            Doc.GetOrCreateRegion(default);
            Doc.SetUnderlay(10, 10, 0, 1);
            Doc.SetSettings(10, 10, 0, TileSettings.Indoors);
            Doc.AddObject("roof_flat", 10, 10, 1, 0);
            Options = new TileWorldViewOptions { PropLayers = [Trees()], Log = Logs.Add };
            View = new TileWorldView(Scene, Doc, Catalogs, new GreyboxMeshResolver(), Options, null, Dispatcher,
                key => { if (key.Kind == TileWorldBuildKind.InteriorCut) Builds++; });
            if (profileManaged) View.LoadRegion(default, TileRegionResidencyState.Gameplay);
            else View.LoadRegion(default);
            // Settle unrelated ground, cover and prop jobs before observing the interior worker.
            View.SettleForCapture(default);
            InteriorTestWorker.Run(Dispatcher);
            View.InteriorMeshes = Meshes;
        }

        public void Dirty() => View.MarkDirty(new TileRect(10, 10, 2, 2), 0);
        public void Complete(Vector3 focus = default)
        {
            View.Draw(focus);
            InteriorTestWorker.Run(Dispatcher);
            View.Draw(focus);
        }
        public void Dispose()
        {
            InteriorTestWorker.Run(Dispatcher);
            View.Dispose();
        }
    }
}
