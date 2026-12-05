using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using Role = KhaozEngine.Tests.Gpu.TemporalDetailFrozenPrograms.Role;

namespace KhaozEngine.Tests.Gpu;

/// <summary>THE FINE HISTORY STORES AND PRESENTS WHAT ITS FROZEN PROGRAMS DO, compared after every frame.</summary>
public sealed class TemporalDetailExactCostGpuTests(TemporalDetailExactCostFixture fixture, ITestOutputHelper output)
    : IClassFixture<TemporalDetailExactCostFixture>
{
    const int Frames = 12, CutFrame = 8;

    public enum CameraPath { Moving, Still, SlowPan, ThirdPan }

    static readonly Role[] QualifiedRoles = [Role.Classify, Role.Resolve, Role.DepthStore, Role.Update];

    [TemporalProductionGateGpuTheory]
    [InlineData(TemporalUpscale.Native, false, CameraPath.Moving)]
    [InlineData(TemporalUpscale.Native, false, CameraPath.Still)]
    [InlineData(TemporalUpscale.Native, false, CameraPath.SlowPan)]
    [InlineData(TemporalUpscale.Native, false, CameraPath.ThirdPan)]
    [InlineData(TemporalUpscale.Native, true, CameraPath.Moving)]
    [InlineData(TemporalUpscale.Native, true, CameraPath.Still)]
    [InlineData(TemporalUpscale.Native, true, CameraPath.SlowPan)]
    [InlineData(TemporalUpscale.Native, true, CameraPath.ThirdPan)]
    [InlineData(TemporalUpscale.Quality, false, CameraPath.Moving)]
    [InlineData(TemporalUpscale.Quality, false, CameraPath.Still)]
    [InlineData(TemporalUpscale.Quality, false, CameraPath.SlowPan)]
    [InlineData(TemporalUpscale.Quality, false, CameraPath.ThirdPan)]
    [InlineData(TemporalUpscale.Quality, true, CameraPath.Moving)]
    [InlineData(TemporalUpscale.Quality, true, CameraPath.Still)]
    [InlineData(TemporalUpscale.Quality, true, CameraPath.SlowPan)]
    [InlineData(TemporalUpscale.Quality, true, CameraPath.ThirdPan)]
    public void Shipped_fine_programs_store_and_present_what_the_frozen_programs_do(
        TemporalUpscale preset, bool shadowed, CameraPath path)
    {
        fixture.Reset(preset, shadowed, qualify: true);
        TemporalDetailExactCostFixture.View shipped = fixture.Shipped, frozen = fixture.Frozen, translated = fixture.Translated;
        IGpuDevice device = fixture.Device;
        string label = $"{preset} {(shadowed ? "shadowed" : "fully lit")} {path}";
        output.WriteLine($"{device.Backend} on {device.Capabilities.DeviceName}, {label}, {TemporalDetailExactCostFixture.Width}x"
            + $"{TemporalDetailExactCostFixture.Height}, {Frames} frames, cut at {CutFrame}");
        var comparison = new TemporalStillHistoryComparison(output, device, $"{label} archive vs shipped");
        var qualification = new TemporalStillHistoryComparison(output, device, $"{label} original vs archive");
        var precision = TemporalResolvePrecisionPolicy.For(device);
        var references = QualifiedRoles.Select(role => TemporalFrozenOraclePrograms.Detail(role, precision)).ToArray();
        var translatedRoles = references.Select(input => (input.Id, input.Variant)).ToArray();
        var translatedStages = references.Select(input => TemporalDecisionDrawIdentity.Bundled(device.Backend, input.Program)).ToArray();
        var rawRoles = references.Select(input => TemporalDecisionDrawIdentity.Legacy(device.Backend,
            TemporalVisibilityFrozenDClosure.FullscreenVertex, input.Source(device.Backend))).ToArray();
        var shippedRoles = TemporalDetailStoreStructure.ShippedPrograms(preset == TemporalUpscale.Native);
        var shippedStages = shippedRoles.Select(role =>
            TemporalDecisionDrawIdentity.Bundled(device.Backend, Render3DShaderBundle.Get(role.Id, role.Variant))).ToArray();
        Action<Scene3D, int> shippedPath = Path(shipped.Stage, path), frozenPath = Path(frozen.Stage, path);
        Action<Scene3D, int> translatedPath = Path(translated.Stage, path);
        for (int frame = 0; frame < Frames; frame++)
        {
            if (frame == CutFrame)
            {
                frozen.Frame.Scene.CameraCut();
                translated.Frame.Scene.CameraCut();
                shipped.Frame.Scene.CameraCut();
            }
            byte[] originalOutput = frozen.Draw(frozenPath, frame), archiveOutput = translated.Draw(translatedPath, frame);
            CheckFrame(frozen.Frame, frame, shadowed);
            CheckFrame(translated.Frame, frame, shadowed);
            RequireStages(device.Backend, frozen.Recorder, rawRoles);
            fixture.Submitted.RequirePasses(TemporalDetailStoreStructure.DetailSteps(translated.Recorder), translatedRoles);
            RequireStages(device.Backend, translated.Recorder, translatedStages);
            qualification.Frame(frame, TemporalStillHistoryComparison.Side.Of(frozen.Frame),
                TemporalStillHistoryComparison.Side.Of(translated.Frame), originalOutput, archiveOutput);
            CompareStores(device, frame, frozen.Frame, translated.Frame);
            Assert.Equal(TemporalDetailStoreStructure.Recorded(frozen.Recorder, frozen.Frame.Scene),
                TemporalDetailStoreStructure.Recorded(translated.Recorder, translated.Frame.Scene));
            Assert.Equal(frozen.Frame.Scene.LastFrameStats.DrawCalls, translated.Frame.Scene.LastFrameStats.DrawCalls);

            byte[] actual = shipped.Draw(shippedPath, frame);
            CheckFrame(shipped.Frame, frame, shadowed);
            fixture.Submitted.RequirePasses(TemporalDetailStoreStructure.DetailSteps(shipped.Recorder), shippedRoles);
            RequireStages(device.Backend, shipped.Recorder, shippedStages);
            comparison.Frame(frame, TemporalStillHistoryComparison.Side.Of(translated.Frame),
                TemporalStillHistoryComparison.Side.Of(shipped.Frame), archiveOutput, actual);
            CompareStores(device, frame, translated.Frame, shipped.Frame);
            CheckStructure(preset, frame, translated, shipped);
        }
        qualification.AssertComplete();
        comparison.AssertComplete();
        if (shadowed)
            Assert.Contains(TemporalVisibilityHistoryGpuTests.Read(device, shipped.Frame.Scene.ResolvedVisibilityTarget!),
                value => value < byte.MaxValue);
    }

    [GpuFact]
    public void FineQualificationRejectsProductionUpdateUnderTheFrozenKeyAtTheSubmittedDraw()
    {
        IGpuDevice device = fixture.Device;
        var precision = TemporalResolvePrecisionPolicy.For(device);
        var references = QualifiedRoles.Select(role => TemporalFrozenOraclePrograms.Detail(role, precision)).ToArray();
        string update = references.Single(input => input.Id == "temporalFrozen.fine-update").Id;
        var forwarding = new ShaderOverrideGpuDevice(device, source => source,
            programRewrite: program => program.Id == update ? Render3DShaderBundle.Get("temporal.detail-update") : program);
        var submitted = new TemporalSubmittedPrograms();
        using var view = new TemporalDetailExactCostFixture.View(submitted.Record(forwarding, recordSets: false),
            TemporalDetailFrozenPrograms.Resolve(precision), TemporalDetailStores.SeparateForTests);
        view.Frame.Scene.Post.Temporal.Upscale = TemporalUpscale.Native;
        view.Draw(Path(view.Stage, CameraPath.Moving), 0);
        CheckFrame(view.Frame, 0, shadowed: false);
        submitted.RequirePasses(TemporalDetailStoreStructure.DetailSteps(view.Recorder),
            references.Select(input => (input.Id, input.Variant)).ToArray());

        var stages = references.Select(input => TemporalDecisionDrawIdentity.Bundled(device.Backend, input.Program)).ToArray();
        Assert.ThrowsAny<XunitException>(() => RequireStages(device.Backend, view.Recorder, stages));
        stages[^1] = TemporalDecisionDrawIdentity.Bundled(device.Backend, Render3DShaderBundle.Get("temporal.detail-update"));
        RequireStages(device.Backend, view.Recorder, stages);
    }

    static void RequireStages(GpuBackendKind backend, RecordingGpuCommandList recorder, TemporalDecisionDrawIdentity[] roles)
    {
        var draws = TemporalDetailStoreStructure.DetailSteps(recorder).Select(step => step.Pipeline)
            .OfType<IGpuPipeline>().ToArray();
        Assert.Equal(roles.Length, draws.Length);
        for (int i = 0; i < roles.Length; i++) roles[i].RequireStages(backend, draws[i]);
    }

    /// <summary>The shared views aged through other cases draw what a fresh view draws from the same phase.</summary>
    [GpuFact]
    public void The_aged_shared_view_matches_a_fresh_view_at_the_same_phase_after_a_reset()
    {
        fixture.Reset(TemporalUpscale.Quality, shadowed: true);
        for (int frame = 0; frame < 3; frame++)
            fixture.Shipped.Draw(Path(fixture.Shipped.Stage, CameraPath.ThirdPan), frame);
        fixture.Reset(TemporalUpscale.Native, shadowed: false);
        using var fresh = new TemporalDetailExactCostFixture.View(fixture.Device);
        fresh.Frame.SkipFrames(checked((int)fixture.Shipped.Frame.Scene.CurrentFrameView.FrameIndex));
        Action<Scene3D, int> shared = Path(fixture.Shipped.Stage, CameraPath.Moving), own = Path(fresh.Stage, CameraPath.Moving);
        for (int frame = 0; frame < Frames; frame++)
            Assert.Equal(fresh.Draw(own, frame), fixture.Shipped.Draw(shared, frame));
    }

    /// <summary>The Fine cost capture's moving field, or its first frame under a still camera or a steady pan.</summary>
    internal static Action<Scene3D, int> Path(FrontStage stage, CameraPath path)
    {
        Action<Scene3D, int> field = TemporalResolveCostPerfGpuTests.FieldScene(stage);
        if (path == CameraPath.Moving) return field;
        float pixels = path switch
        {
            CameraPath.Still => 0f,
            CameraPath.SlowPan => 0.08f,
            CameraPath.ThirdPan => 1f / 3f,
            _ => throw new ArgumentOutOfRangeException(nameof(path)),
        };
        return (scene, frame) =>
        {
            field(scene, 0);
            scene.Camera.Target = new Vector3(pixels * stage.PixelWorld * frame, 0f, 0f);
        };
    }

    // The archive uses a separate depth draw and visibility copy while shipped Fine folds the stores.
    static void CheckStructure(TemporalUpscale preset, int frame, TemporalDetailExactCostFixture.View archive,
        TemporalDetailExactCostFixture.View shipped)
    {
        TemporalHistory history = shipped.Frame.Scene.TemporalHistory;
        bool matching = history.InternalWidth == history.DisplayWidth && history.InternalHeight == history.DisplayHeight;
        Assert.Equal(preset == TemporalUpscale.Native, matching);
        foreach (TemporalDetailExactCostFixture.View view in new[] { archive, shipped })
        {
            Scene3D scene = view.Frame.Scene;
            Assert.Equal(TemporalDetailStoreStructure.Expected(view.Stores, matching),
                TemporalDetailStoreStructure.Recorded(view.Recorder, scene));
        }
        Assert.True(archive.Frame.Scene.LastFrameStats.DrawCalls - shipped.Frame.Scene.LastFrameStats.DrawCalls
            == (matching ? 1 : 0), $"frame {frame}: the folded depth store draws once fewer only at matching grids");
    }

    static void CheckFrame(TemporalFixture fx, int frame, bool shadowed)
    {
        Scene3D scene = fx.Scene;
        Assert.True(scene.ResolvedLastRenderForTests, $"frame {frame}: the scene did not resolve");
        Assert.Equal(TemporalHistoryDetail.Fine, scene.TemporalHistoryDetailInEffect);
        Assert.Equal(!shadowed, scene.TemporalResolveRendererForTests!.LastCurrentVisibilityFullyLit);
        if (frame == CutFrame) Assert.Equal(TemporalResetReason.CameraCutRequested, scene.TemporalHistory.LastReset);
    }

    static readonly (string Name, Func<TemporalFixture, IGpuTexture> Target)[] Stores =
    [
        ("fine atlas", static fx => fx.Scene.TemporalHistory.DetailStore!.Color(fx.Scene.TemporalHistory.WriteIndex)),
        ("child 0", static fx => fx.Scene.TemporalHistory.DetailStore!.ChildForTests(0)),
        ("child 1", static fx => fx.Scene.TemporalHistory.DetailStore!.ChildForTests(1)),
        ("child 2", static fx => fx.Scene.TemporalHistory.DetailStore!.ChildForTests(2)),
        ("child 3", static fx => fx.Scene.TemporalHistory.DetailStore!.ChildForTests(3)),
        ("classification", static fx => fx.Scene.TemporalHistory.DetailStore!.ClassificationForTests),
        ("previous depth", static fx => fx.Scene.TemporalHistory.PreviousDepth(fx.Scene.TemporalHistory.WriteIndex)),
        ("visibility history", static fx => fx.Scene.TemporalResolveRendererForTests!.VisibilityHistory
            .Texture(fx.Scene.TemporalHistory.WriteIndex)),
    ];

    // The entry pairs keep R8 and depth exact on every device. No owner limits the fine stores or the classification.
    static void CompareStores(IGpuDevice device, int frame, TemporalFixture frozen, TemporalFixture shipped)
    {
        foreach ((string name, Func<TemporalFixture, IGpuTexture> target) in Stores)
        {
            IGpuTexture left = target(frozen), right = target(shipped);
            Assert.Equal((left.Width, left.Height, left.Format), (right.Width, right.Height, right.Format));
            byte[] a = TemporalVisibilityFullyLitGpuTests.Bytes(device, left), b = TemporalVisibilityFullyLitGpuTests.Bytes(device, right);
            if (a.AsSpan().SequenceEqual(b)) continue;
            int stride = a.Length / checked((int)(left.Width * left.Height));
            int texel = Enumerable.Range(0, a.Length).First(i => a[i] != b[i]) / stride;
            Assert.Fail($"frame {frame}: {name} differs first at ({texel % left.Width},{texel / left.Width}): frozen "
                + $"{Convert.ToHexString(a, texel * stride, stride)}, shipped {Convert.ToHexString(b, texel * stride, stride)}");
        }
    }
}
