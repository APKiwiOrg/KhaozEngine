using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Attachments;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed class CoverageRecessionPublicationGpuTests(ITestOutputHelper output)
{
    [GpuFact]
    public void Pulled_motion_reads_the_submitted_pose_at_the_previous_base()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        using var observed = new CoverageRecessionObservedDevice(gpu.GpuDevice);
        using var scene = new CoverageRecessionNativeScene(observed, new(4, 4), 1, covered: true);
        scene.Scene.Camera.Azimuth = MathF.PI;
        scene.Scene.Camera.Elevation = 0;
        scene.Scene.Camera.OrthoSize = 1;
        using var native = gpu.GpuDevice.Factory.CreateCommandList();
        using var recorded = new RecordingGpuCommandList(native)
            { CaptureBindings = true, CaptureInstancedBindings = true, CapturePayloads = true };

        scene.Prepare(0);
        recorded.Begin(); scene.Render(recorded); recorded.End(); scene.Submission.Submit(native);
        var previous = scene.Owners[0].Request.Surface;
        var then = MotionExpectation.Snapshot(scene.Scene.Camera);

        MotionKey actor = scene.Owners[0].Actor;
        var submitted = scene.Scene.CoverageHistoryForTests(actor);
        scene.Palette[0] = Matrix4x4.CreateTranslation(0, 0, .125f);
        using (var discarded = gpu.GpuDevice.Factory.CreateCommandList())
        {
            scene.Prepare(1);
            discarded.Begin(); scene.Render(discarded); discarded.End();
            Assert.Equal(submitted, scene.Scene.CoverageHistoryForTests(actor));
            scene.Submission.Abandon();
        }
        Assert.Equal(submitted, scene.Scene.CoverageHistoryForTests(actor));

        Vector3 translation = new(.0625f, 0, 0);
        scene.Palette[0] = Matrix4x4.CreateTranslation(translation);
        recorded.Clear();
        scene.Prepare(0);
        recorded.Begin(); scene.Render(recorded); recorded.End(); scene.Submission.Submit(native);
        scene.AssertPublished();
        var surface = scene.Owners[0].Request.Surface;
        Assert.Same(previous.Current, surface.Previous);
        Assert.Equal(previous.CurrentBase, surface.PreviousBase);
        Assert.NotEqual((surface.Current, surface.CurrentBase), (surface.Previous, surface.PreviousBase));
        var motionDraw = Assert.Single(recorded.Bindings, draw => observed.Pass(draw) == "motion");
        observed.AssertPulling(recorded, motionDraw, surface);

        var motion = scene.Scene.ReadMotionTargetForTests();
        var expected = MotionExpectation.Moved(scene.Scene.Camera, then, translation, Vector3.Zero, motion.Width, motion.Height);
        bool Centre(int x, int y) => Math.Abs(x - motion.Width / 2) <= 2 && Math.Abs(y - motion.Height / 2) <= 2;
        Assert.True(MotionExpectation.AssertCovered(motion, Centre) > 0);
        Assert.True(MotionExpectation.AssertDrawnPixels(motion, (_, _) => expected, .05f, Centre) > 0);
    }

    public static TheoryData<float, bool, string, string> ShadowCasterRoutes => new()
    {
        { 0, false, "coverage.cascade", "coverage.point" },
        { .4f, false, "coverage.cascade-dissolve", "coverage.point-dissolve" },
        { .4f, true, "coverage.cascade-dissolve-inverted", "coverage.point-dissolve-inverted" },
    };

    [GpuTheory, MemberData(nameof(ShadowCasterRoutes))]
    public void Every_pass_draws_the_selected_surface_and_submitted_previous_surface(
        float dissolve, bool invert, string expectedCascade, string expectedPoint)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        using var observed = new CoverageRecessionObservedDevice(gpu.GpuDevice);
        var fixture = new CoverageRecessionBodySizeFixture(4, 4);
        using var scene = new CoverageRecessionNativeScene(observed, fixture, 1, covered: true, dissolve, invert);
        var evidence = new List<CoveragePassEvidence>();
        scene.Scene.CoveragePassObserverForTests = evidence.Add;
        using var native = gpu.GpuDevice.Factory.CreateCommandList();
        using var recorded = new RecordingGpuCommandList(native)
        { CaptureBindings = true, CaptureInstancedBindings = true, CaptureComputeBindings = true, CapturePayloads = true };
        // First submission establishes point-shadow resources and the previous selected row.
        scene.Prepare(0); recorded.Begin(); scene.Render(recorded); recorded.End(); scene.Submission.Submit(native);
        CoverageSurfaceRange prior = scene.Owners[0].Request.Surface;
        evidence.Clear(); recorded.Clear();
        scene.Prepare(1); recorded.Begin(); scene.Render(recorded); recorded.End(); scene.Submission.Submit(native);
        gpu.GpuDevice.WaitForIdle();
        Assert.NotEmpty(evidence);
        foreach (string pass in new[] { "motion", "cascade", "point", "full", "visible" })
            Assert.Contains(evidence, e => e.Pass == pass);
        Assert.All(evidence, e =>
        {
            Assert.Equal(scene.Owners[0].Actor, e.Actor);
            Assert.Same(evidence[0].Surface, e.Surface);
            Assert.Same(evidence[0].Previous, e.Previous);
            Assert.Equal(fixture.Topology.Indices.Length, e.IndexCount);
        });
        CoverageSurfaceRange current = scene.Owners[0].Request.Surface;
        Assert.Same(prior.Current, current.Previous);
        Assert.Equal(prior.CurrentBase, current.PreviousBase);
        // Inspect actual native resource sets at the recorded draws, not only logical observer tokens.
        AssertDrawBindings(observed, recorded, scene, current, evidence.Count, expectedCascade, expectedPoint);
        var carry = recorded.ComputeBindings.Where(dispatch => observed.CarryStages.ContainsKey(dispatch.Pipeline)).ToArray();
        Assert.Equal(CoverageCarryKernelTests.ProgramIds, carry.Select(dispatch => observed.ComputePipelines[dispatch.Pipeline].Id));
        Assert.All(carry, dispatch => Assert.True(observed.ComputePipelines[dispatch.Pipeline].PreciseMath));
        var publication = observed.Sets[carry[^1].Sets[0].Set].Resources;
        Assert.Same(current.Current, publication[4]);
        CoverageRecessionComputeGpuTests.AssertSurface(gpu.GpuDevice, fixture, current, 1,
            Vector3.UnitZ, 1, Vector3.Zero);
        Assert.NotNull(scene.Scene.CoverageHistoryForTests(scene.Owners[0].Actor).SurfaceToken);
        output.WriteLine($"All-pass native publication, {gpu.Backend}, {gpu.GpuDevice.Capabilities.DeviceName}, fixture {fixture.FixtureHash}, table {fixture.TableHash}");
        scene.Submission.Dispose();
    }

    internal static void AssertDrawBindings(CoverageRecessionObservedDevice observed, RecordingGpuCommandList recorded,
        CoverageRecessionNativeScene scene, CoverageSurfaceRange current, int expectedDraws, string expectedCascade,
        string expectedPoint)
    {
        var pulling = recorded.Bindings.Where(b => observed.Pass(b) is not null).ToArray();
        Assert.True(expectedDraws > 0);
        Assert.Equal(expectedDraws, pulling.Length);
        foreach (string pass in new[] { "motion", "cascade", "point", "full", "visible" })
            Assert.Contains(pulling, draw => observed.Pass(draw) == pass);
        Assert.All(pulling, draw =>
        {
            observed.AssertPulling(recorded, draw, current);
            switch (observed.Pass(draw))
            {
                case "cascade": observed.AssertBoundProgram(draw, expectedCascade, ""); break;
                case "point": observed.AssertBoundProgram(draw, expectedPoint, ""); break;
                case "motion": Assert.Same(scene.Scene.SkinnedGpuMaterialSetAt(scene.Host), draw.Sets[1].Set); break;
                case "full" or "visible": Assert.Same(scene.Scene.SkinnedOutlineMaterialSetAt(scene.Host), draw.Sets[1].Set); break;
            }
        });
    }
}

/// <summary>Real runtime preparation and drawing shared by native correctness and the bounded cost unit.</summary>
internal sealed class CoverageRecessionNativeScene : IDisposable
{
    internal const int Width = 320, Height = 240;
    internal readonly Scene3D Scene = null!;
    internal readonly GpuFrameSubmission Submission = null!;
    internal readonly SkinnedHostCoverage[] Owners = [];
    internal readonly int ActorCount;
    internal readonly SkinnedMeshHandle Host;
    internal readonly Matrix4x4[] Palette = [Matrix4x4.Identity];
    internal readonly CoverageRecessionBodySizeFixture Fixture;
    readonly IGpuTexture color = null!;
    readonly IGpuFramebuffer target = null!;
    readonly CoverageSupportSurface support;
    readonly MeshHandle equipment;
    readonly bool covered;
    readonly float dissolve;
    readonly bool invertShadowDissolve;
    readonly RigidInstanceDraw[] draws = new RigidInstanceDraw[1], frozen = new RigidInstanceDraw[1];
    readonly CoverageEquipmentCommand[] memberships;
    readonly CoverageCommandPose[] commands = new CoverageCommandPose[1];

    internal CoverageRecessionNativeScene(IGpuDevice device, CoverageRecessionBodySizeFixture fixture, int actors, bool covered,
        float dissolve = 0, bool invertShadowDissolve = false)
    {
        Fixture = fixture; this.covered = covered; ActorCount = actors;
        this.dissolve = dissolve;
        this.invertShadowDissolve = invertShadowDissolve;
        try
        {
            color = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            target = device.Factory.CreateFramebuffer(null, color);
            // Equipment coverage exists on the managed renderer alone.
            Func<Scene3D> construct = () => new Scene3D(device, target.Outputs, renderer: RendererKind.Managed);
            Scene = device is CoverageRecessionObservedDevice observer ? observer.Construct(construct) : construct();
            Submission = new(device); // F03. Default capacity, one scene-owned aggregate participant for all actors.
            Scene.Post.Starfield = false;
            Scene.Post.RenderScale = RenderScale.MatchViewport;
            Scene.FrustumCulling = false;
            Scene.UseGpuSkinning = true;
            Scene.ForceTemporalForTests = true;
            Scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            Scene.Post.Quality.Shadows.PointShadows.MaxDynamicLightsPerFrame = 1;
            Host = Scene.LoadSkinnedMesh(fixture.Mesh, Scene.LoadTexture([240, 160, 80, 255], 1, 1));
            var glb = new SkinnedAttachmentGlbFixture();
            glb.Root.Remove("skins"); glb.MeshNode.Remove("skin");
            glb.Primitives[0]!["attributes"]!.AsObject().Remove("JOINTS_0");
            glb.Primitives[0]!["attributes"]!.AsObject().Remove("WEIGHTS_0");
            var panel = CoverageFixture.CurvedPanel(false);
            glb.Accessors[0]!["bufferView"] = glb.AddView(MemoryMarshal.AsBytes(panel.RigidPositions.AsSpan()).ToArray());
            glb.Accessors[0]!["count"] = panel.RigidPositions.Length;
            glb.Accessors[0]!["min"] = new JsonArray(-1, -1, .02f);
            glb.Accessors[0]!["max"] = new JsonArray(1, 1, .2f);
            glb.Primitives[0]!["indices"] = glb.Accessors.Count;
            glb.Accessors.Add(new JsonObject
            {
                ["bufferView"] = glb.AddView(MemoryMarshal.AsBytes(panel.RigidIndices.AsSpan()).ToArray()),
                ["componentType"] = 5125,
                ["count"] = panel.RigidIndices.Length,
                ["type"] = "SCALAR"
            });
            byte[] bytes = glb.Build();
            var source = GltfLoader.LoadCoverageSource(bytes, "synthetic-support");
            support = CoverageSupportSurface.Compile(source, [new(0, 0, 0, 4)], Matrix4x4.Identity);
            equipment = Scene.LoadMesh(GltfLoader.LoadPartsWithMaterials(bytes, "synthetic-support")[0].Mesh);
            memberships = [new(1, support)];
            Owners = new SkinnedHostCoverage[covered ? actors : 0];
            for (int i = 0; i < Owners.Length; i++)
            {
                Owners[i] = Scene.CreateHostCoverage(fixture.Skeleton, [Host], fixture.Table);
                Owners[i].BindActor(MotionKey.From((ulong)i + 1));
                Owners[i].ReserveEquipment(1);
            }
        }
        catch (Exception error)
        {
            var cleanup = (device as CoverageRecessionObservedDevice)?.Cleanup ?? new CoverageRecessionCleanup();
            cleanup.Active = true;
            DisposeSubmission(cleanup);
            DisposeAfterDrain(cleanup);
            if (cleanup.DrainFailed) cleanup.Retain(this);
            if (cleanup.FirstError is not null) error.Data["coverage.construction.cleanup"] = cleanup.Snapshot();
            throw;
        }
    }

    internal void Prepare(int frame, float transition = 1, Matrix4x4? coverageWorld = null)
    {
        Submission.Begin(); Scene.BeginFrame(Submission);
        Queue(frame, transition, coverageWorld);
        Scene.PrepareFrame(Width, Height);
    }

    internal void Queue(int frame, float transition = 1, Matrix4x4? coverageWorld = null)
    {
        Scene.AddLight(new(0, 1, 1), Color.White, 10, 1, LightShadow.Dynamic);
        for (int i = 0; i < ActorCount; i++)
        {
            MotionKey key = MotionKey.From((ulong)i + 1);
            Matrix4x4 model = Matrix4x4.CreateTranslation((i % 8 - (ActorCount > 1 ? 3.5f : 0)) * .2f, i / 8 * .2f, 0);
            Matrix4x4 equipmentWorld = coverageWorld ?? model;
            draws[0] = new(equipment, equipmentWorld);
            SkinnedCoverageFrame token = default;
            if (covered)
            {
                var owner = Owners[i];
                if (!Scene.TryStageCoverageEquipment(owner.Actor, (ulong)i + 1, memberships, draws, frozen, out var failure))
                    throw new CoverageFrameStateException(failure);
                commands[0] = new(1, (ulong)i + 1, owner.Topology, 0, support, equipmentWorld, equipmentWorld,
                    -2, 2, .125f, .02f, 1, transition);
                bool selected = owner.TryPrepare(Palette, model, new(frame % 3 == 2 ? 30ul : frame % 2 == 0 ? 10ul : 20ul),
                    commands, owner.Actor, out token, out failure);
                if (!selected && failure.Code != CoverageFailureCode.TableHole) throw new CoverageFrameStateException(failure);
            }
            Scene.Draw(covered ? frozen[0] : draws[0]);
            var group = Scene.BeginMeshOutline(Color.White, 2);
            var draw = new SkinnedInstanceDraw(Host, model)
            { Motion = key, Coverage = token, Dissolve = dissolve, InvertShadowDissolve = invertShadowDissolve };
            Scene.DrawSkinned(draw, Palette);
            Scene.DrawSkinnedOutline(group, draw, Palette);
        }
    }

    internal void Render(IGpuCommandList list) => Scene.RenderInternal(list, Width, Height, target);
    internal void AssertPublished()
    {
        if (!covered) return;
        foreach (var owner in Owners)
        {
            Assert.True(owner.Request.Published, Scene.CoverageFailureFor(owner.Actor).Code.ToString());
            Assert.NotNull(Scene.CoverageHistoryForTests(owner.Actor).SurfaceToken);
        }
    }
    public void Dispose()
    {
        var cleanup = new CoverageRecessionCleanup();
        DisposeSubmission(cleanup);
        DisposeAfterDrain(cleanup);
        cleanup.ThrowIfFailed();
    }

    void DisposeSubmission(CoverageRecessionCleanup cleanup)
    {
        if (!cleanup.DrainFailed && Submission is not null) cleanup.Release("submission", Submission.Dispose);
    }

    internal void DisposeAfterDrain(CoverageRecessionCleanup cleanup)
    {
        if (cleanup.DrainFailed) return;
        for (int i = 0; i < Owners.Length; i++)
            if (Owners[i] is { } owner) cleanup.Release("owner." + i, owner.Dispose);
        if (Scene is not null) cleanup.Release("scene", Scene.Dispose);
        if (cleanup.DrainFailed || Scene is { DisposalSafeForDependants: false }) return;
        if (target is not null) cleanup.Release("target", target.Dispose);
        if (color is not null) cleanup.Release("color", color.Dispose);
    }
}
