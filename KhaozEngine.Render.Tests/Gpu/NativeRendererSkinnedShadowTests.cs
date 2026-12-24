using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererSkinnedShadowTests(ITestOutputHelper output)
{
    const int Width = 160, WideWidth = 208, Height = 112;

    [NativeRendererCandidateTheory]
    [InlineData("casters", false)]
    [InlineData("casters", true)]
    [InlineData("static_light", false)]
    [InlineData("static_light", true)]
    [InlineData("dynamic_light", false)]
    [InlineData("dynamic_light", true)]
    [InlineData("crowded_lights", false)]
    [InlineData("crowded_lights", true)]
    [InlineData("received", false)]
    [InlineData("received", true)]
    [InlineData("far_origin", false)]
    [InlineData("far_origin", true)]
    [InlineData("later_view", false)]
    [InlineData("later_view", true)]
    [InlineData("occluded", false)]
    [InlineData("msaa", false)]
    [InlineData("combined", false)]
    [InlineData("combined", true)]
    public void CastingSkinsMatchManagedMapsAndPixels(string row, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool later = row is "later_view" or "combined", keyed = Stage.HasKeyShadow(row), lit = Stage.HasLamps(row);
        string name = $"skin_shadows_{row}_{(cpuSkinning ? "cpu" : "gpu")}";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        var shots = new List<byte[]>();
        bool repeatCompared = false;
        int observed = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new Stage(scene, row);
            scene.UseGpuSkinning = !cpuSkinning;
            return frame =>
            {
                if (later && frame == 2)
                {
                    // A second view of the frame before, with skins its first view did not have.
                    stage.DrawCasters(frame + 1);
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                stage.Draw(frame);
            };
        }, output, compareGolden: false, frames: row is "crowded_lights" or "combined" ? 6 : 5, compareEveryFrame: true,
            compareCascadeUploads: keyed, captureComparison: shots.Add, repeatRender: frame => later && frame == 2,
            shadows: new ShadowSettings
            {
                Mode = keyed ? ShadowMode.ShadowMap : ShadowMode.Off, ShadowMapResolution = 256, ShadowNearDistance = 14f,
            }, compareUploads: (managed, native, trace) =>
            {
                repeatCompared |= CompareRepeats(device, name + "_repeat", repeats, managed, native, WideWidth, Height, output);
                PairedSkinShadows.Compare(managed, native, trace, output);
                if (lit)
                    PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: observed > 0);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row is "occluded" or "combined" ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
                if (keyed) Assert.Equal(2, native.CulledSkinnedInstances);
                Stage.CheckWork(row, observed++, native.LastShadowPassDiagnostics);
            });
        Assert.Equal(later, repeatCompared);
        if (row == "received")
        {
            // Only the shadow of a box, then of a skin, changes these frames, and neither caster is drawn.
            Assert.True(Changed(shots[1], shots[2]) > 900);
            Assert.True(Changed(shots[2], shots[4]) > 900);
        }
        CheckValidation(device);
    }

    // What each frame queues, and whether the cascades are drawn for it. A view that is dropped or refused between two
    // frames holds the opposite of the second one, and must leave no trace.
    static readonly (string Skin, string Between, bool Drawn)[] Visits =
    [
        ("none", "", true),
        ("none", "", false),
        ("outside", "", true),
        ("outside", "", true),
        ("inside", "dropped", true),
        ("inside", "", true),
        ("none", "dropped", true),
        ("none", "refused", false),
        ("opted out", "dropped", false),
    ];

    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCascadesAreDrawnWhileASkinCastsAndOnceMoreAfterTheLastOneLeft(bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var drawn = new List<bool>();
        var atlases = new List<float[]>();
        int refused = 0;
        PairedRendererParity.Run(device, "skin_shadow_visit_" + (cpuSkinning ? "cpu" : "gpu"), Width, Height, scene =>
        {
            var stage = new Stage(scene, "casters");
            scene.UseGpuSkinning = !cpuSkinning;
            return frame =>
            {
                var (skin, between, _) = Visits[frame];
                if (between.Length != 0)
                {
                    scene.Post.Quality.AntiAliasing = between == "refused" ? AntiAliasing.Temporal : AntiAliasing.Off;
                    stage.DrawVisit(skin == "inside" ? "none" : "inside");
                    scene.PrepareFrame(Width, Height);
                    if (between == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        Refuse(device, scene, Width, Height, NativeRendererFeature.Skinning);
                        refused++;
                    }
                    scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
                    scene.Begin();
                }
                stage.DrawVisit(skin);
            };
        }, output, compareGolden: false, frames: Visits.Length, compareEveryFrame: true, shadows: new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowNearDistance = 8f, ShadowMaxDistance = 12f,
        }, compareUploads: (managed, native, trace) =>
        {
            PairedSkinShadows.Compare(managed, native, trace, output);
            drawn.Add(native.LastShadowPassDiagnostics.Rendered);
            atlases.Add(native.ReadNativeShadowMap());
        });
        Assert.Equal(Visits.Select(visit => visit.Drawn), drawn);
        Assert.Equal(1, refused);
        // The skin outside every cascade leaves the map as it was, and so does the one that went.
        Assert.Equal(atlases[0], atlases[3]);
        Assert.NotEqual(atlases[0], atlases[5]);
        Assert.Equal(atlases[0], atlases[6]);
        CheckValidation(device);
    }

    // The fixtures of the managed suite that need a skin to cast, each on a device of its own.
    [NativeRendererCandidateTheory]
    [InlineData("golden", false)]
    [InlineData("static light", false)]
    [InlineData("aged scene", false)]
    [InlineData("dynamic light", false)]
    [InlineData("dynamic light", true)]
    [InlineData("second light", false)]
    [InlineData("second light", true)]
    [InlineData("half dissolve", false)]
    [InlineData("half dissolve", true)]
    [InlineData("off camera under a lamp", false)]
    [InlineData("off camera under a lamp", true)]
    [InlineData("near radius", false)]
    [InlineData("near radius", true)]
    [InlineData("exclusion box", false)]
    [InlineData("exclusion box", true)]
    [InlineData("large origin", false)]
    [InlineData("large origin", true)]
    [InlineData("both arms", false)]
    [InlineData("off camera under the sun", false)]
    [InlineData("off camera under the sun", true)]
    [InlineData("outside every map", false)]
    [InlineData("outside every map", true)]
    [InlineData("garment flags under the sun", false)]
    [InlineData("garment flags under the sun", true)]
    [InlineData("garment flags under a lamp", false)]
    [InlineData("garment flags under a lamp", true)]
    [InlineData("shadow only garment under the sun", false)]
    [InlineData("shadow only garment under the sun", true)]
    [InlineData("shadow only garment under a lamp", false)]
    [InlineData("shadow only garment under a lamp", true)]
    public void CastingFixturesHoldOnNative(string fixture, bool cpuSkinning)
    {
        bool gpuSkinning = !cpuSkinning;
        int light = fixture.EndsWith("the sun", StringComparison.Ordinal) ? 1 : 2;
        Action run = fixture switch
        {
            "golden" => () => Lamps(tests => tests.StaticBentCasterGoldenMatchesCommittedGrid()),
            "static light" => () => Lamps(tests => tests.StaticPixelsShowRigidAndBentSkinnedShadowsWhileRigidBaseStaysCached()),
            "aged scene" => () => Lamps(tests => tests.AgedSharedSceneMatchesAFreshSceneAfterPointShadowConfigurationChanges()),
            "dynamic light" => () => Lamps(tests => tests.DynamicLightDrawsRigidAndBentSkinnedCastersIntoBaseOnly(gpuSkinning)),
            "second light" => () => Lamps(tests => tests.BaseRowOneAndTransientRowZeroLandUnderTheSecondLight(gpuSkinning)),
            "half dissolve" => () => Lamps(tests => tests.HalfDissolveThinsTheSkinnedShadowAndOptOutKeepsTheBodyVisible(gpuSkinning)),
            "off camera under a lamp" => () => Lamps(tests => tests.OffCameraSkinnedCasterShadowsAnOnCameraReceiverWithKeyLightOff(gpuSkinning)),
            "near radius" => () => Lamps(tests => tests.NearRadiusDiscardsAWholeSkinnedCasterButKeepsPartialFragments(gpuSkinning)),
            "exclusion box" => () => Lamps(tests => tests.ExclusionBoxDiscardsAWholeSkinnedCasterButKeepsPartialFragments(gpuSkinning)),
            "large origin" => () => Lamps(tests =>
            {
                foreach (var (dynamicLight, dissolve) in new[] { (false, 0f), (true, 0f), (false, .5f) })
                    tests.LargeOriginKeepsStaticDynamicAndDissolvedShadowCoverage(gpuSkinning, dynamicLight, dissolve);
            }),
            "both arms" => new Render3DGpuSkinningGpuTests().ShadowParity_FlagOnVsOff,
            "off camera under the sun" =>
                () => new SkinnedFrustumCullingGpuTests()
                    .OffCameraSkinnedCaster_IsCulledFromTheMainPass_YetStillWritesTheShadowMap(gpuSkinning),
            "outside every map" =>
                () => new SkinnedFrustumCullingGpuTests()
                    .SkinnedCaster_OutsideBothTheCameraAndShadowVolumes_WritesNoShadowTexelsAndIsFullyCulled(gpuSkinning),
            "garment flags under the sun" or "garment flags under a lamp" => () => Garment(tests =>
            {
                foreach (var flags in SkinnedAttachmentSetGoldenTests.FlagCases())
                    if (flags[0].Equals(gpuSkinning) && flags[4].Equals(light))
                        tests.Mixed_dissolve_and_shadow_flags_match_rigid_controls(gpuSkinning, (float)flags[1], (float)flags[2],
                            (bool)flags[3], light);
            }),
            "shadow only garment under the sun" or "shadow only garment under a lamp" =>
                () => Garment(tests => tests.Shadow_only_omits_colour_and_still_changes_the_receiver(gpuSkinning, light)),
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        };
        SkinnedFixturePreview.HoldOnNative($"{fixture.Replace(' ', '_')}_{(cpuSkinning ? "cpu" : "gpu")}", run, output);

        static void Lamps(Action<SkinnedPointShadowGoldenTests> draw)
        {
            using var scene = new SkinnedPointShadowScene();
            draw(new SkinnedPointShadowGoldenTests(scene));
        }

        void Garment(Action<SkinnedAttachmentSetGoldenTests> draw)
        {
            using var scene = new SkinnedAttachmentGpuScene();
            draw(new SkinnedAttachmentSetGoldenTests(scene, output));
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("partial shadow", false)]
    [InlineData("partial shadow", true)]
    [InlineData("plain arguments", false)]
    public void CasterPolicyFixturesHoldOnNative(string fixture, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var tests = new SkinnedShadowCasterPolicyGpuTests(output)
        {
            Capture = (name, width, height, setup, draw, frames) =>
            {
                byte[] pixels = [];
                PairedRendererParity.Run(gpu.GpuDevice, name, width, height, scene =>
                {
                    KeptCascadeDepth.Enable(scene);
                    setup(scene);
                    return _ => draw(scene);
                }, output, compareGolden: false, frames: frames, compareEveryFrame: true, compareCascadeUploads: true,
                    captureComparison: native => pixels = native);
                return pixels;
            },
        };
        if (fixture == "partial shadow")
            tests.A_dissolving_skinned_caster_casts_a_partial_shadow_and_an_opted_out_one_casts_none(!cpuSkinning);
        else
            tests.CastsShadows_true_and_dissolve_zero_match_the_plain_skinned_draw();
        CheckValidation(gpu.GpuDevice);
    }

    static int Changed(byte[] before, byte[] after)
    {
        int count = 0;
        for (int i = 0; i < before.Length; i += 4)
            if (Math.Abs(before[i] - after[i]) > 8) count++;
        return count;
    }

    sealed class Stage
    {
        const int Casters = 9;
        const float Stray = 14f;
        static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
        static readonly Vector3 Sun = new(-.5f, -.8f, -.3f);

        readonly Scene3D _scene;
        readonly string _row;
        readonly Vector3 _origin;
        readonly MeshHandle _floor, _box;
        readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.3f, 1.7f, 8, 8, 4, Axis.Y);
        readonly SkinnedMeshHandle _plain, _masked;

        internal static bool HasKeyShadow(string row) =>
            row is "casters" or "far_origin" or "later_view" or "occluded" or "msaa" or "combined";

        internal static bool HasLamps(string row) =>
            row is "static_light" or "dynamic_light" or "crowded_lights" or "received" or "far_origin" or "later_view" or "combined";

        internal Stage(Scene3D scene, string row)
        {
            (_scene, _row) = (scene, row);
            _origin = row == "far_origin" ? FarOrigin : Vector3.Zero;
            KeptCascadeDepth.Enable(scene);
            scene.RenderOrigin = _origin;
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.LightDirection = Sun;
            post.Hdr.Enabled = row is "occluded" or "msaa" or "combined";
            post.Bloom.Enabled = row == "combined";
            post.AmbientOcclusion.Enabled = row is "occluded" or "combined";
            post.Quality.AntiAliasing = row == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            if (!HasKeyShadow(row)) post.LightColor = post.FillLightColor = new Color(.1f, .1f, .1f);
            var points = post.Quality.Shadows.PointShadows;
            points.Enabled = HasLamps(row);
            points.FaceResolution = 64;
            points.MaxShadowedLights = 6;
            points.MaxStaticRebuildsPerFrame = 8;
            points.MaxDynamicLightsPerFrame = 1;
            scene.Camera.Azimuth = .55f;
            scene.Camera.AspectRatio = (float)Width / Height;
            // The first cascade then ends just behind the skins.
            if (HasKeyShadow(row)) scene.Camera.Distance = 10f;
            _floor = scene.LoadMesh(MeshPrimitives.Tile(80f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
            _plain = scene.LoadSkinnedMesh(_tube);
            const int texels = AlphaCutoutShadowGpuTests.TexN;
            _masked = scene.LoadSkinnedMesh(_tube, new Scene3D.SurfaceMaps(
                scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
        }

        internal static void CheckWork(string row, int frame, in ShadowPassDiagnostics work)
        {
            if (HasKeyShadow(row))
            {
                Assert.True(work.Rendered);
                Assert.Equal(Casters, work.SkinnedCasterCount);
                Assert.Equal(Casters * work.CascadeCount, work.SkinnedDrawCalls);
            }
            var draws = (work.PointDynamicSkinnedDrawCalls > 0, work.PointStaticTransientSkinnedDrawCalls > 0,
                work.PointStaticFallbackSkinnedDrawCalls > 0);
            switch (row)
            {
                case "static_light":
                    // The first frame asks for the atlas, and the second one for the transient row.
                    Assert.Equal((false, frame >= 2, frame == 1), draws);
                    break;
                case "dynamic_light":
                    Assert.Equal((frame >= 1, false, false), draws);
                    Assert.Equal(frame >= 1 ? 1 : 0, work.PointDynamicRenders);
                    break;
                case "crowded_lights":
                    // Only a light that a mover once made complete keeps drawing its skins without a transient row.
                    Assert.Equal((false, frame >= 2, frame is 3 or 4), draws);
                    int[] demand = [0, 1, 1, 3, 5, 5], rows = [0, 0, 1, 1, 3, 5];
                    Assert.Equal((demand[frame], rows[frame]), (work.PointTransientDemand, work.PointTransientRowsRendered));
                    break;
            }
        }

        internal void Draw(int frame)
        {
            if (_row == "received")
            {
                DrawReceiver(frame);
                return;
            }
            _scene.Camera.Frame(_origin + new Vector3(frame * .05f, .4f, 0f), new Vector3(6f, 2f, 6f));
            _scene.EffectTimeSeconds = frame / 30f;
            _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
            _scene.Draw(_box, World(-1.9f, .5f, 1.2f), new Color(.7f, .3f, .25f));
            DrawLamps(frame);
            DrawCasters(frame);
        }

        // Every kind of caster, behind a skin that casts nothing, so no index is also the index of its caster.
        internal void DrawCasters(int frame)
        {
            var skin = new SkinnedInstanceDraw(_plain, Spot(0)) { Tint = new Color(.8f, .6f, .3f) };
            Add(skin with { CastsShadows = false }, .2f);
            Add(skin with { Model = Spot(1) }, .1f);
            Add(skin with { Model = Spot(2), Dissolve = .5f, DissolveEdgeWidth = .05f }, .15f);
            Add(skin with { Model = Spot(3), Dissolve = .45f, DissolveComplement = 1f }, .2f);
            Add(skin with { Model = Spot(4), Dissolve = .4f, InvertShadowDissolve = true }, .25f);
            Add(skin with { Mesh = _masked, Model = Spot(5) }, .3f);
            Add(skin with { Model = Spot(6), ShadowOnly = true }, .35f);
            // Off camera towards the sun, so only its shadow is in view.
            Add(skin with { Model = Matrix4x4.CreateTranslation(_origin + new Vector3(.4f, .3f, .2f) - Sun * 12f) }, .4f);
            // Its rest bounds are outside the first cascade and the view, and its pose brings it back.
            Add(skin with { Model = World(Stray + 1.6f, 0f, 1.1f) }, .3f, Matrix4x4.CreateTranslation(-Stray, 0f, 0f));
            Add(skin with { Mesh = _masked, Model = Spot(7), Dissolve = .3f }, .1f);

            void Add(in SkinnedInstanceDraw draw, float bend, Matrix4x4? shift = null)
            {
                var pose = MotionTestScene.Bent(_tube, bend + frame * .07f);
                if (shift is { } moved)
                    for (int bone = 0; bone < pose.Length; bone++) pose[bone] *= moved;
                _scene.DrawSkinned(draw, pose);
            }
        }

        internal void DrawVisit(string skin)
        {
            _scene.Camera.Frame(new Vector3(0f, .4f, 0f), new Vector3(16f, 2f, 16f));
            _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
            _scene.Draw(_box, World(-1.9f, .5f, 1.2f), new Color(.7f, .3f, .25f));
            if (skin == "none") return;
            // In view, far behind the last cascade.
            var place = skin == "outside" ? _scene.Camera.Forward * 60f : Vector3.Zero;
            _scene.DrawSkinned(new SkinnedInstanceDraw(_plain, Matrix4x4.CreateTranslation(place))
                { CastsShadows = skin != "opted out" }, _tube.RestPose);
        }

        void DrawLamps(int frame)
        {
            var lamp = new Vector3(-.6f, 2.4f, .4f);
            switch (_row)
            {
                case "static_light":
                    DrawMover(1f, frame);
                    Lamp(lamp, LightShadow.Static(1));
                    break;
                case "dynamic_light":
                    Lamp(lamp + new Vector3(frame * .1f, 0f, 0f), LightShadow.Dynamic);
                    // Further from the eye, so it is the one past the budget.
                    Lamp(lamp - Vector3.Normalize(_scene.Camera.Eye - _origin) * 40f, LightShadow.Dynamic);
                    break;
                case "crowded_lights":
                    // The nearest lights get the transient rows of the last frame's demand, and the second one waits longest.
                    if (frame == 3) DrawMover(-2.4f, frame);
                    Lamp(lamp with { Y = 3.2f }, LightShadow.Static(1));
                    if (frame >= 3) Lamp(new Vector3(-2.6f, 1.6f, -1f), LightShadow.Static(2), 3.2f);
                    if (frame >= 3) Lamp(new Vector3(-2.2f, 1.9f, 1.8f), LightShadow.Static(3), 3f);
                    if (frame >= 4) Lamp(lamp with { X = 1.4f, Y = 3f }, LightShadow.Static(4));
                    if (frame >= 4) Lamp(lamp with { Z = 1.6f, Y = 3.1f }, LightShadow.Static(5));
                    break;
                case "far_origin" or "later_view" or "combined":
                    DrawMover(1f, frame);
                    Lamp(lamp, LightShadow.Static(1));
                    Lamp(new Vector3(1.8f, 2.2f, -1f + frame * .1f), LightShadow.Dynamic);
                    break;
            }
        }

        void DrawMover(float x, int frame) =>
            _scene.Draw(new RigidInstanceDraw(_box, Matrix4x4.CreateScale(.6f) * World(x, .4f, 1.4f - frame * .2f))
                { ShadowMobility = ShadowCasterMobility.Dynamic });

        // One tube across the view beside a lamp. A box, then a skin, comes between them and is never drawn.
        void DrawReceiver(int frame)
        {
            _scene.Camera.Frame(new Vector3(0f, 0f, 0f), new Vector3(2.2f, 2.2f, 2.2f));
            var body = Matrix4x4.CreateScale(3.4f, 2.4f, 3.4f) * World(0f, -1.6f, 0f);
            _scene.DrawSkinned(new SkinnedInstanceDraw(_plain, body) { CastsShadows = false }, _tube.RestPose);
            var eye = Vector3.Normalize(_scene.Camera.Eye);
            var lamp = eye * 4f;
            Lamp(lamp, LightShadow.Static(1));
            var between = Matrix4x4.CreateTranslation(eye * 2.4f);
            if (frame is 2 or 3)
                _scene.Draw(new RigidInstanceDraw(_box, Matrix4x4.CreateScale(2f, .35f, 2f) * between) { ShadowOnly = true });
            if (frame >= 3)
                _scene.DrawSkinned(new SkinnedInstanceDraw(_plain, Matrix4x4.CreateScale(1.4f, .8f, 1.4f)
                    * Matrix4x4.CreateTranslation(0f, -.7f, 0f) * between) { ShadowOnly = true }, _tube.RestPose);
        }

        void Lamp(Vector3 position, LightShadow shadow, float radius = 7f) =>
            _scene.AddLight(_origin + position, Color.White, radius, 1.6f, shadow);

        Matrix4x4 Spot(int index) => Matrix4x4.CreateRotationY(index * .7f)
            * World((index % 4 - 1.5f) * 1.2f, 0f, (index / 4 - .5f) * 1.5f);

        Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));
    }
}
