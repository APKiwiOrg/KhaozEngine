using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererSettingsTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Settings()
    {
        for (int row = 0; row < PairwiseRenderSettings.Cases.Count; row++)
            yield return [row];
    }

    [NativeRendererCandidateTheory]
    [MemberData(nameof(Settings))]
    public void SettingsDrawNativelyWithinThePairedPixelBar(int row)
    {
        using var gpu = OpenCandidate();
        var settings = PairwiseRenderSettings.Cases[row];
        output.WriteLine(settings.Label);
        try
        {
            PairedRendererParity.Run(gpu.GpuDevice, $"settings_{row}", PairwiseRenderSettings.Width,
                PairwiseRenderSettings.Height, scene => Stage(scene, settings),
                output, compareGolden: false, shadows: settings.MakeShadows(), frames: settings.Frames, compareEveryFrame: true);
        }
        catch (NativeRendererException refusal)
        {
            throw new XunitException($"Renderer refused settings {settings.Label}. {refusal}");
        }
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("irradiance", SceneDebugView.None)]
    [InlineData("detail", SceneDebugView.None)]
    [InlineData("debug view", SceneDebugView.MotionVectors)]
    [InlineData("debug view", SceneDebugView.History)]
    [InlineData("debug view", SceneDebugView.Disocclusion)]
    [InlineData("debug view", SceneDebugView.Reactive)]
    [InlineData("debug view", SceneDebugView.Shimmer)]
    public void SettingsProduceDistinctManagedSignals(string signal, SceneDebugView view)
    {
        using var gpu = OpenCandidate();
        switch (signal)
        {
            case "irradiance":
                Assert.NotEqual(Capture(PairwiseRenderSettings.TemporalSignal(view)).Pixels,
                    Capture(PairwiseRenderSettings.TemporalSignal(view, IndirectDiffuseMode.Directional)).Pixels);
                break;
            case "detail":
                Assert.Equal(TemporalHistoryDetail.Display, Capture(PairwiseRenderSettings.TemporalSignal(view)).Detail);
                Assert.Equal(TemporalHistoryDetail.Fine,
                    Capture(PairwiseRenderSettings.TemporalSignal(view, detail: TemporalHistoryDetail.Fine)).Detail);
                break;
            default:
                var settings = PairwiseRenderSettings.TemporalSignal(view);
                byte[] pixels = Capture(settings).Pixels;
                Assert.NotEqual(Capture(settings, SceneDebugView.None).Pixels, pixels);
                Assert.Contains(Enumerable.Range(1, pixels.Length / 4 - 1),
                    index => !pixels.AsSpan(index * 4, 3).SequenceEqual(pixels.AsSpan(0, 3)));
                if (view is SceneDebugView.Shimmer or SceneDebugView.Reactive or SceneDebugView.Disocclusion)
                    Assert.Contains(Enumerable.Range(0, pixels.Length / 4),
                        index => HasMarkerTint(view, pixels.AsSpan(index * 4, 3)));
                break;
        }
        CheckValidation(gpu.GpuDevice);

        (byte[] Pixels, TemporalHistoryDetail Detail) Capture(PairwiseRenderSettings settings, SceneDebugView? debug = null)
        {
            Action<int>? draw = null;
            using var fixture = new TemporalFixture(PairwiseRenderSettings.Width, PairwiseRenderSettings.Height, scene =>
            {
                draw = Stage(scene, settings);
                if (debug is { } viewOverride) scene.DebugView = viewOverride;
            }, gpu.GpuDevice, renderer: RendererKind.Managed);
            fixture.Frames(settings.Frames - 1, (_, frame) => draw!(frame));
            return (fixture.Frame((_, frame) => draw!(frame)), fixture.Scene.TemporalHistoryDetailInEffect);
        }
    }

    static bool HasMarkerTint(SceneDebugView view, ReadOnlySpan<byte> rgb)
    {
        int tint = view switch
        {
            SceneDebugView.Shimmer => rgb[2] - rgb[0],
            SceneDebugView.Reactive => Math.Min(rgb[0], rgb[1]) - rgb[2],
            SceneDebugView.Disocclusion => rgb[0] - Math.Max(rgb[1], rgb[2]),
            _ => 0,
        };
        return tint >= ShimmerViewTint.Tinted;
    }

    static Action<int> Stage(Scene3D scene, PairwiseRenderSettings settings)
    {
        FenceScene? fence = settings.Shimmer ? new(PairwiseRenderSettings.Width, PairwiseRenderSettings.Height) : null;
        if (fence is null)
            scene.Camera.Frame(new Vector3(0f, .4f, 0f), new Vector3(4f, 2f, 4f));
        else
            fence.Stage.Setup(scene, AntiAliasing.Temporal);
        settings.Configure(scene);
        scene.Post.AmbientIrradiance = IrradianceSH.SkyAndGround(new(.2f, .4f, .8f), new(.5f, .1f, .3f));
        var floor = scene.LoadMesh(MeshPrimitives.Plane(10f, 10f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        return frame =>
        {
            var center = new Vector3(frame * (settings.DebugView == SceneDebugView.Disocclusion ? .5f : .12f), .6f, 0f);
            scene.Draw(floor, Matrix4x4.Identity, new Color(.5f, .55f, .6f));
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(center))
            {
                Motion = MotionKey.From(1),
                Material = Material.Glowing(new Color(1f, .55f, .2f)),
            });
            scene.AddShadowBlob(new ShadowBlob(center, 0f, .65f));
            scene.AddLight(new Vector3(1f, 2f, 2f), Color.White, 5f, 2f, LightShadow.Dynamic);
            if (settings.DebugView == SceneDebugView.Reactive)
                scene.DrawBeam(new Vector3(-2f, 1f, .5f), new Vector3(2f, 1f, .5f), .3f, Color.White);
            fence?.DrawOverWall(scene, 0f);
        };
    }
}
