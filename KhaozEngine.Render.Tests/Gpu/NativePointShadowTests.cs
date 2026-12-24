using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativePointShadowTests(ITestOutputHelper output)
{
    private const int Frames = 4;
    private static readonly Vector3 Lamp = new(0f, 2f, 0f);

    [NativeRendererCandidateTheory]
    [InlineData("static_hdr")]
    [InlineData("static_ldr")]
    [InlineData("slot_budget")]
    [InlineData("soft_face_boundary")]
    [InlineData("clearances")]
    [InlineData("anchored_origin")]
    [InlineData("banded_zero_ndl")]
    [InlineData("combined")]
    [InlineData("moving_rigid")]
    [InlineData("ring_resize")]
    [InlineData("dissolve_static")]
    [InlineData("dissolve_dynamic")]
    [InlineData("dissolve_moving")]
    [InlineData("dissolve_steps")]
    public void PointShadowsMatchManagedPixelsAtlasesAndUploads(string scenario)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        if (gpu.GpuDevice is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);
        int observed = 0;
        var shots = new List<byte[]>();
        var settings = new ShadowSettings { Mode = ShadowMode.Off, ShadowMapResolution = 256 };
        bool staticScene = scenario is "static_hdr" or "static_ldr";
        bool dissolves = scenario.StartsWith("dissolve", StringComparison.Ordinal);
        bool compareAtlas = dissolves
            || scenario is "static_ldr" or "slot_budget" or "anchored_origin" or "moving_rigid" or "ring_resize";
        // The threshold stays in step 8 up to the tie at 8.5, leaves it, then swaps its noise set and its shadow set.
        int[] stepRebuilds = [0, 1, 0, 0, 1, 1, 1, 0];
        int frames = scenario == "dissolve_steps" ? stepRebuilds.Length : Frames;
        PairedRendererParity.Run(gpu.GpuDevice, $"point_shadows_{scenario}", PointShadowScene.Width,
            PointShadowScene.Height, scene => Setup(scene, scenario), output, compareGolden: false, frames: frames,
            shadows: settings, compareEveryFrame: true, captureComparison: shots.Add,
            compareUploads: (managed, native, trace) => PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas),
            verifyFrame: scene =>
            {
                if (scene.LastFrameRenderer != RendererKind.Native) return;
                int frame = observed++;
                if (frame == 0)
                {
                    Assert.False(scene.ResolvedPointShadows.Enabled);
                    Assert.Equal(0, scene.PointShadowedLights);
                }
                else
                {
                    Assert.True(scene.ResolvedPointShadows.Enabled);
                    Assert.True(scene.PointShadowedLights > 0);
                }
                var work = scene.LastShadowPassDiagnostics;
                if (staticScene)
                {
                    Assert.Equal(frame == 1 ? 1 : 0, work.PointStaticRebuilds);
                    Assert.Equal(frame == 1, work.PointFaceDrawCalls > 0);
                }
                if (scenario == "dissolve_steps")
                    Assert.Equal(stepRebuilds[frame], work.PointStaticRebuilds);
                if (scenario is "moving_rigid" or "dissolve_moving" && frame >= 2)
                    Assert.Equal(1, work.PointTransientRowsRendered);
                if (scenario == "slot_budget" && frame >= 1)
                    Assert.Equal(1, work.PointDynamicRenders);
                if (scenario == "ring_resize" && frame is 1 or 2)
                {
                    Assert.Equal(frame == 1 ? 64 : 96, scene.ResolvedPointShadows.FaceResolution);
                    int rows = frame == 1 ? 2 : 1;
                    Assert.Equal(rows, work.PointStaticRebuilds);
                    Assert.Equal(rows * 6 * 256, scene.CopyNativeRecordedDiagnostics(
                        (uint)KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES, []));
                }
            },
            verifyNativeDraws: scenario == "static_ldr" ? (scene, draws) =>
            {
                var work = scene.LastShadowPassDiagnostics;
                Assert.Equal((uint)(scene.LastFrameStats.DrawCalls + 1 + work.PointStaticRebuilds
                    + work.PointFaceDrawCalls), draws);
            } : null);
        Assert.Equal(frames, observed);
        if (staticScene)
        {
            Assert.False(shots[0].AsSpan().SequenceEqual(shots[1]));
            Assert.Equal(shots[1], shots[^1]);
        }
        if (gpu.GpuDevice is CppGpuDevice checkedVulkan) Assert.Equal(0u, checkedVulkan.ValidationState.Errors);
    }

    private static Action<int> Setup(Scene3D scene, string scenario)
    {
        PointShadowScene.Setup(scene);
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = scenario is "static_hdr" or "banded_zero_ndl" or "combined";
        var budget = scene.Post.Quality.Shadows.PointShadows;
        budget.FaceResolution = 64;
        budget.MaxShadowedLights = 2;
        var origin = new Vector3(16777216f, 0, 16777216f);
        if (scenario == "anchored_origin")
        {
            scene.RenderOrigin = origin;
            scene.Camera.Frame(origin, new Vector3(22, 2, 22));
        }
        if (scenario == "soft_face_boundary")
        {
            scene.Camera.Frame(new Vector3(3.6f, 0f, 5.4f), new Vector3(3.6f));
            budget.FaceResolution = 256;
            budget.LightSizeMetres = .5f;
            budget.MaxPenumbraTexels = 16f;
        }
        if (scenario == "slot_budget")
        {
            budget.MaxStaticRebuildsPerFrame = 1;
            budget.MaxDynamicLightsPerFrame = 1;
        }
        if (scenario == "banded_zero_ndl")
            scene.Post.CelBands = 4;
        if (scenario == "combined")
        {
            scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            scene.Post.LightColor = new Color(.25f, .25f, .25f, 1f);
            scene.Post.LightDirection = new Vector3(-.4f, -.8f, -.25f);
            scene.Post.Bloom.Enabled = true;
            scene.Post.Outline = true;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
        }

        var floor = scene.LoadMesh(MeshPrimitives.Plane(40f, 40f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        var fixture = new PointShadowScene.Frame(scene, floor, box);
        return frame =>
        {
            if (scenario == "anchored_origin")
            {
                var anchor = new RenderAnchor((long)origin.X, 0, (long)origin.Z);
                scene.DrawAnchored(new RigidInstanceDraw(floor, Matrix4x4.Identity), anchor);
                scene.DrawAnchored(new RigidInstanceDraw(box,
                    Matrix4x4.CreateScale(.4f, 3f, 6f) * Matrix4x4.CreateTranslation(2.2f, 1.5f, .125f)), anchor);
                scene.AddLightAnchored(new Vector3(.125f + frame * .25f, 2f, 0), anchor, Color.White, 12f, 1.6f,
                    LightShadow.Static(37).WithExclusionBox(new Vector3(-.5f, 1f, -.5f), new Vector3(.5f, 3f, .5f)));
                return;
            }

            fixture.DrawFloor();
            if (scenario.StartsWith("dissolve", StringComparison.Ordinal))
            {
                Dissolving(frame);
                fixture.AddLight(Lamp, Color.White, 12f, PointShadowScene.Intensity,
                    scenario == "dissolve_dynamic" ? LightShadow.Dynamic : LightShadow.Static(37));
                return;
            }
            fixture.DrawWall(scenario == "slot_budget" && frame == 3 ? 1f : 0f);
            if (scenario == "ring_resize")
            {
                if (frame < 2)
                    fixture.AddLight(new Vector3(0, 2, 4), Color.White, 12, .5f, LightShadow.Static(-4));
                if (frame == 1)
                {
                    var replacement = budget.Clone();
                    replacement.FaceResolution = 96;
                    scene.RequestPointShadowSettings(replacement);
                }
            }
            if (scenario == "slot_budget")
            {
                Vector3 a = new(0, 2, -4);
                Vector3 b = new(0, 2, 4);
                if (frame % 2 == 0)
                    fixture.AddLight(a, new Color(0, 0, 1, 1), 12, 1.6f, LightShadow.Dynamic);
                fixture.AddLight(a, new Color(1, 0, 0, 1), 12, 1.6f, LightShadow.Static(50));
                fixture.AddLight(b, Color.White, 12, .5f, LightShadow.Static(-4));
                fixture.AddLight(b, new Color(0, 1, 0, 1), 12, 1.6f, LightShadow.Dynamic);
                if (frame % 2 != 0)
                    fixture.AddLight(a, new Color(0, 0, 1, 1), 12, 1.6f, LightShadow.Dynamic);
                return;
            }
            if (scenario == "moving_rigid")
                scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(1f, .5f, frame * .5f))
                    { ShadowMobility = ShadowCasterMobility.Dynamic });
            if (scenario == "combined")
                fixture.AddLight(new Vector3(4, 2, 2), new Color(0, 0, 1, 1), 9f, 3f);
            var request = LightShadow.Static(37);
            if (scenario == "clearances")
            {
                fixture.DrawLampOnItsBracket(Lamp);
                request = frame < 2 ? request.WithNearRadius(.3f)
                    : request.WithExclusionBox(Lamp - new Vector3(.24f), Lamp + new Vector3(.24f));
            }
            var position = scenario switch
            {
                "soft_face_boundary" => new Vector3(0, 5f, 0),
                "banded_zero_ndl" => new Vector3(0, .6f, 0),
                _ => Lamp,
            };
            fixture.AddLight(position, Color.White, 12f, PointShadowScene.Intensity, request);
        };

        void Dissolving(int frame)
        {
            float threshold = scenario switch
            {
                "dissolve_dynamic" => .2f + frame * .15f,
                "dissolve_steps" => frame switch { < 2 => .5f, 2 => .52f, 3 => .53125f, _ => .54f },
                _ => .5f,
            };
            bool steps = scenario == "dissolve_steps", moving = scenario == "dissolve_moving";
            var wall = new RigidInstanceDraw(box, Wall(2.2f, 1.5f))
            {
                Dissolve = threshold,
                DissolveComplement = steps && frame >= 5 ? 1f : 0f,
                InvertShadowDissolve = steps && frame >= 6,
            };
            scene.Draw(wall);
            if (steps) return;
            scene.Draw(new RigidInstanceDraw(box, Wall(-2.2f, 1.5f)) { Dissolve = .35f, InvertShadowDissolve = true });
            scene.Draw(new RigidInstanceDraw(box, Wall(-2.9f, .8f)));
            scene.Draw(wall with { World = Wall(2.9f, .8f), DissolveComplement = 1f });
            if (!moving) return;
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(1f, .5f, frame * .5f))
                { Dissolve = .4f, ShadowMobility = ShadowCasterMobility.Dynamic });
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(-1f, .5f, frame * -.5f))
                { Dissolve = .6f, InvertShadowDissolve = true, ShadowMobility = ShadowCasterMobility.Dynamic });
        }

        static Matrix4x4 Wall(float x, float y) =>
            Matrix4x4.CreateScale(.4f, y * 2f, 6f) * Matrix4x4.CreateTranslation(x, y, 0f);
    }
}
