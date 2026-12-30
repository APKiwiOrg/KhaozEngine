using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Terrain;

/// <summary>Ground cover expanded off the scene thread and taken over by the scene as a finished batch.</summary>
public sealed class GroundCoverPreparationTests
{
    static GroundCoverBatch Cover() => new(Array.ConvertAll(new[] { "grass", "clover", "grass", "missing" }, id =>
        new GroundCoverInstance(id, new Vector3(1f, 0f, 1f),
            Matrix4x4.CreateRotationY(.3f) * Matrix4x4.CreateTranslation(1f, 0f, 1f), .25f)));

    static readonly string[] ModelIds = ["grass", "clover", "missing"];

    sealed class Stage : IDisposable
    {
        readonly MotionTestScene _host = new();

        internal Stage()
        {
            Grass = Scene.LoadMesh(MeshPrimitives.Box(1f));
            Meshes = new() { ["grass"] = [Grass, Scene.LoadMesh(MeshPrimitives.Box(.5f))], ["clover"] = [Grass] };
        }

        internal Scene3D Scene => _host.Scene;
        internal MeshHandle Grass { get; }
        internal Dictionary<string, IReadOnlyList<MeshHandle>> Meshes { get; }
        internal Dictionary<string, FoliageMotionProfile> Motion { get; } = new() { ["grass"] = new(.3f, .15f, .4f, .035f) };
        internal GroundCoverRenderOptions Options => new()
        {
            UseGpuBatches = true, FadeMode = GroundCoverFadeMode.HeightScale, MotionProfiles = Motion,
        };

        internal GroundCoverFoliage Prepare(GroundCoverBatch cover) =>
            Scene.CaptureGroundCover(Meshes, Options, ModelIds)!.Build(cover);

        internal FoliageBatch? Adopt(GroundCoverFoliage prepared) => Scene.AdoptGroundCover(prepared, Meshes, Options);

        public void Dispose() => _host.Dispose();
    }

    [Fact]
    public async Task AWorkerBuildIsTheBatchThatTheNextDrawSubmits()
    {
        using var stage = new Stage();
        GroundCoverBatch cover = Cover();
        GroundCoverFoliageCapture capture = stage.Scene.CaptureGroundCover(stage.Meshes, stage.Options, ModelIds)!;
        GroundCoverFoliage prepared = await Task.Run(() => capture.Build(cover));
        var bindings = new GroundCoverGpuBindings(cover);
        bindings.Refresh(stage.Meshes, stage.Options);
        using FoliageBatch direct = stage.Scene.CreateFoliageBatch(bindings.Expand());

        FoliageBatch adopted = stage.Adopt(prepared)!;

        Assert.NotEmpty(direct.Pending!);
        Assert.Equal(direct.Layout.InputOrder, adopted.Layout.InputOrder);
        Assert.Equal(MemoryMarshal.AsBytes(direct.Pending.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(adopted.Pending.AsSpan()).ToArray());
        int drawn = stage.Scene.DrawGroundCover(cover, stage.Meshes, Vector3.Zero, stage.Options);
        Assert.Equal(adopted.Count, drawn);
        Assert.False(adopted.IsDisposed);
    }

    public enum Change { Policy, ModelParts, UnloadedMesh, InstancedDrawing }

    [Theory]
    [InlineData(Change.Policy)]
    [InlineData(Change.ModelParts)]
    [InlineData(Change.UnloadedMesh)]
    [InlineData(Change.InstancedDrawing)]
    public void ABuildThatNoLongerHoldsIsThrownAway(Change change)
    {
        using var stage = new Stage();
        GroundCoverFoliage prepared = stage.Prepare(Cover());
        GroundCoverRenderOptions options = stage.Options;
        switch (change)
        {
            case Change.Policy: stage.Motion["grass"] = new(.2f, .1f, .3f, .02f); break;
            case Change.ModelParts: stage.Meshes["missing"] = [stage.Grass]; break;
            case Change.UnloadedMesh: stage.Scene.UnloadMesh(stage.Grass); break;
            default: options = new() { UseGpuBatches = false }; break;
        }

        Assert.Null(stage.Scene.AdoptGroundCover(prepared, stage.Meshes, options));
    }

    [Fact]
    public void InstancedDrawingHasNothingToPrepare()
    {
        using var stage = new Stage();

        Assert.Null(stage.Scene.CaptureGroundCover(stage.Meshes, new GroundCoverRenderOptions(), ModelIds));
    }

    [Fact]
    public void AnAdoptedBatchIsReleasedWithItsCoverAndWhenAnotherReplacesIt()
    {
        using var stage = new Stage();
        GroundCoverBatch cover = Cover();
        FoliageBatch first = stage.Adopt(stage.Prepare(cover))!;

        FoliageBatch second = stage.Adopt(stage.Prepare(cover))!;

        Assert.True(first.IsDisposed);
        Assert.False(second.IsDisposed);
        stage.Scene.ReleaseGroundCover(cover);
        Assert.True(second.IsDisposed);
    }
}
