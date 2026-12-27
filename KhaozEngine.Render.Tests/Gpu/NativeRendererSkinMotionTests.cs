using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererSkinMotionTests(ITestOutputHelper output)
{
    const int Width = 160, WideWidth = 208, Height = 112, Frames = 7;

    [NativeRendererCandidateTheory]
    [InlineData("motion", false)]
    [InlineData("motion", true)]
    [InlineData("vectors", false)]
    [InlineData("vectors", true)]
    [InlineData("ldr", false)]
    [InlineData("ldr", true)]
    [InlineData("occluded", false)]
    [InlineData("occluded", true)]
    [InlineData("shadows", false)]
    [InlineData("shadows", true)]
    [InlineData("origin", false)]
    [InlineData("origin", true)]
    [InlineData("later_view", false)]
    [InlineData("later_view", true)]
    [InlineData("combined", false)]
    [InlineData("combined", true)]
    public void SkinsWriteTheMotionManagedWrites(string row, bool cpuSkinning) =>
        Hold(row, cpuSkinning, row == "combined" ? TemporalUpscale.Performance : TemporalUpscale.Native, fine: row == "combined");

    public static IEnumerable<object[]> Presets()
    {
        foreach (var preset in Enum.GetValues<TemporalUpscale>())
            foreach (bool fine in new[] { false, true })
                foreach (bool cpuSkinning in new[] { false, true })
                    yield return [preset, fine, cpuSkinning];
    }

    [NativeRendererCandidateTheory]
    [MemberData(nameof(Presets))]
    public void EveryPresetResolvesSkinsLikeManaged(TemporalUpscale preset, bool fine, bool cpuSkinning) =>
        Hold($"{preset}_{(fine ? "fine" : "display")}", cpuSkinning, preset, fine);

    void Hold(string row, bool cpuSkinning, TemporalUpscale preset, bool fine)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool later = row is "later_view" or "combined", cascades = row is "shadows" or "combined", repeatCompared = false;
        bool resolves = row is not ("motion" or "vectors"), occluded = row is "occluded" or "combined";
        string name = $"skin_motion_{row}_{(cpuSkinning ? "cpu" : "gpu")}";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        var repeatMotion = new Dictionary<Scene3D, MotionTargetReadback>();
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new Stage(scene, row, preset, fine);
            return frame =>
            {
                if (later && frame == 4)
                {
                    scene.UseGpuSkinning = (row == "combined") != cpuSkinning;
                    // Twice the skins of the first view, so the second one grows what holds their last poses.
                    stage.DrawSkins(frame + 5);
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    repeatMotion[scene] = SkinnedFixturePreview.ReadMotion(scene);
                    scene.Begin();
                }
                scene.UseGpuSkinning = cpuSkinning == (later && frame % 2 == 1);
                stage.Draw(frame);
            };
        }, output, compareGolden: false, frames: Frames, compareEveryFrame: true, compareCascadeUploads: cascades,
            shadows: new ShadowSettings { Mode = cascades ? ShadowMode.ShadowMap : ShadowMode.Off, ShadowMapResolution = 256 },
            repeatRender: frame => later && frame == 4, compareBeforePixels: (managed, native, trace) =>
            {
                if (repeatMotion.Remove(managed, out var expected) && repeatMotion.Remove(native, out var actual))
                    PairedSkinMotion.RequireSameBits(expected, actual);
                repeatCompared |= CompareRepeats(device, name + "_repeat", repeats, managed, native, WideWidth, Height, output);
                CheckMoving(managed, native, trace);
                NativeRendererAmbientOcclusionTests.CompareOcclusion(managed, native, trace);
                Assert.Equal(occluded ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled, native.EffectiveAmbientOcclusion);
                Assert.Equal(cascades, native.LastShadowPassDiagnostics.Active);
                if (resolves)
                    Assert.Equal(fine ? TemporalHistoryDetail.Fine : TemporalHistoryDetail.Display, native.TemporalHistoryDetailInEffect);
            });
        Assert.Equal(later, repeatCompared);
        CheckValidation(device);
    }

    // What happens to the skins between two recorded frames decides which last pose the second of them reads.
    [NativeRendererCandidateTheory]
    [InlineData("skipped", false)]
    [InlineData("skipped", true)]
    [InlineData("dropped", false)]
    [InlineData("dropped", true)]
    [InlineData("refused", false)]
    [InlineData("refused", true)]
    [InlineData("drawn after the record", false)]
    [InlineData("drawn after the record", true)]
    [InlineData("switched halfway", false)]
    [InlineData("switched halfway", true)]
    [InlineData("off for a frame", false)]
    [InlineData("off for a frame", true)]
    [InlineData("resized", false)]
    [InlineData("resized", true)]
    [InlineData("cut", false)]
    [InlineData("cut", true)]
    [InlineData("mesh unloaded", false)]
    [InlineData("mesh unloaded", true)]
    public void AFrameReadsTheLastPosesThatManagedReads(string path, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        string name = $"skin_motion_{path.Replace(' ', '_')}_{(cpuSkinning ? "cpu" : "gpu")}";
        bool ownBegin = path is "drawn after the record" or "off for a frame";
        int refused = 0, histories = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new Stage(scene, "motion", TemporalUpscale.Native, fine: false);
            scene.UseGpuSkinning = !cpuSkinning;
            return frame =>
            {
                Action? halfway = null;
                bool between = frame is 2 or 5;
                switch (path)
                {
                    case "skipped" or "dropped" or "refused" when between:
                        stage.Draw(frame + 7);
                        if (path == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                        if (path != "skipped") scene.PrepareFrame(Width, Height);
                        // What is queued after the preparation reaches the next frame too.
                        if (path == "dropped") stage.DrawSkins(frame + 9);
                        if (path == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                        {
                            RefusedNativeView.Refuse(device, scene, RendererKind.Native, Width, Height);
                            refused++;
                        }
                        scene.Begin();
                        break;
                    case "drawn after the record":
                        if (between) stage.DrawSkins(frame + 7);
                        scene.Begin();
                        break;
                    case "off for a frame":
                        scene.ForceTemporalForTests = !between;
                        scene.Begin();
                        break;
                    case "switched halfway" when frame is 2 or 3:
                        halfway = () => scene.ForceTemporalForTests = frame == 3;
                        break;
                    case "resized" when frame == 3:
                        scene.Post.RenderScale = RenderScale.FixedInternal;
                        (scene.Post.RenderWidth, scene.Post.RenderHeight) = (120, 84);
                        break;
                    case "cut" when frame == 3:
                        scene.CameraCut();
                        break;
                }
                stage.Draw(frame, halfway);
                if (path == "mesh unloaded") stage.DrawSpare(frame, unload: between);
            };
        }, output, compareGolden: false, frames: Frames, compareEveryFrame: true, repeatRender: _ => ownBegin,
            shadows: new ShadowSettings { Mode = ShadowMode.Off }, compareBeforePixels: (managed, native, trace) =>
            {
                CheckMoving(managed, native, trace);
                if (native.LastTemporalDiagnostics.HistoryValid) histories++;
            });
        Assert.Equal(path == "refused" ? 2 : 0, refused);
        Assert.Equal(path switch { "switched halfway" => 4, "off for a frame" => 2, "resized" or "cut" => 5, _ => 6 }, histories);
        CheckValidation(device);
    }

    void CheckMoving(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        int moving = PairedSkinMotion.Compare(managed, native, trace, output);
        if (native.LastTemporalDiagnostics.HistoryValid && native.TemporalActive)
            Assert.True(moving > 100, $"only {moving} pixels moved against the ground");
    }

    internal sealed class Stage
    {
        static readonly Color Edge = new(.1f, 1f, .2f, 1f);
        // Between the render origins of the stepping row.
        static readonly Vector3 FarSite = new(200f, 0f, -200f);

        readonly Scene3D _scene;
        readonly bool _lamps, _steps;
        readonly Vector3 _site;
        readonly MeshHandle _floor, _box;
        // 480 vertices, so the skins of a first frame fit the first buffers of both arms and the later ones do not.
        readonly SkinnedGltfMesh _fourBones = SkinnedMeshBuilder.BuildTube(.3f, 1.6f, 23, 20, 4, Axis.Y);
        readonly SkinnedGltfMesh _sixBones = SkinnedMeshBuilder.BuildTube(.35f, 1.4f, 23, 20, 6, Axis.Y);
        readonly SkinnedMeshHandle _plain, _mapped, _other;
        SkinnedMeshHandle? _spare;

        internal Stage(Scene3D scene, string row, TemporalUpscale preset, bool fine)
        {
            _scene = scene;
            _lamps = row is "shadows" or "combined";
            _steps = row is "origin" or "combined";
            if (_steps) _site = FarSite;
            NativeRendererResolveTests.Resolving(scene, preset, fine);
            var post = scene.Post;
            if (row is "motion" or "vectors") post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.ForceTemporalForTests = row == "motion";
            if (row == "vectors") scene.DebugView = SceneDebugView.MotionVectors;
            post.LightDirection = new Vector3(-.5f, -.8f, -.3f);
            post.Hdr.Enabled = row != "ldr";
            post.Bloom.Enabled = row == "combined";
            post.AmbientOcclusion.Enabled = row is "occluded" or "combined";
            var points = post.Quality.Shadows.PointShadows;
            points.Enabled = _lamps;
            points.FaceResolution = 64;
            points.MaxShadowedLights = 2;
            points.MaxDynamicLightsPerFrame = 1;
            _floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
            _plain = scene.LoadSkinnedMesh(_fourBones);
            _mapped = scene.LoadSkinnedMesh(_fourBones, new Scene3D.SurfaceMaps(scene.LoadTexture([200, 90, 40, 255], 1, 1), alphaCutoff: .5f));
            _other = scene.LoadSkinnedMesh(_sixBones);
        }

        internal void Draw(int frame, Action? halfway = null)
        {
            if (_steps) _scene.RenderOrigin = new Vector3(128f * (1 + frame / 2 % 2), 0f, -128f * (1 + frame / 3 % 2));
            _scene.Camera.Target = _site + new Vector3(.06f * frame, .5f, .03f * frame);
            _scene.EffectTimeSeconds = frame / 30f;
            _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
            // The first box moves under the key of a skin.
            Box(1, new Vector3(-2.6f + .2f * frame, .5f, 2.2f));
            Box(20, new Vector3(2.4f, .5f + .1f * frame, 2.2f));
            if (_lamps)
            {
                _scene.AddLight(_site + new Vector3(-1.2f, 2.6f, .4f), Color.White, 6f, 1.2f, LightShadow.Static(1));
                _scene.AddLight(_site + new Vector3(1.4f - frame * .1f, 2.6f, -.6f), new Color(1f, .7f, .4f), 6f, 1f, LightShadow.Dynamic);
            }
            DrawSkins(frame, halfway);

            void Box(ulong key, Vector3 at) => _scene.Draw(new RigidInstanceDraw(_box,
                Matrix4x4.CreateRotationY(.4f) * World(at.X, at.Y, at.Z)) { Tint = new Color(.7f, .3f, .25f), Motion = MotionKey.From(key) });
        }

        internal void DrawSkins(int frame, Action? halfway = null)
        {
            Skin(0, 0, frame, frame);
            // A pose that moves on a still world, and the reverse.
            Skin(1, 1, 0, frame);
            Skin(2, 2, frame, 0, skin => skin with { Mesh = _mapped });
            Skin(3, 3, frame, frame, Eroding);
            halfway?.Invoke();
            Skin(4, 4, frame, frame, skin => Eroding(skin) with { DissolveComplement = 1f });
            // Two skins under one key.
            Skin(5, 5, frame, frame);
            Skin(6, 5, -frame, .5f * frame);
            // A key that changes to a mesh with other bones and back.
            if (frame / 2 % 2 == 0) Skin(7, 7, frame, frame);
            else Skin(7, 7, frame, frame, skin => skin with { Mesh = _other }, _sixBones);
            if (frame < 2) return;
            // Out of the view in the third frame, back in the fourth, and not submitted in the fifth.
            if (frame != 5) Skin(8, 8, frame, frame, frame == 3 ? skin => skin with { Model = World(300f, 0f, 0f) } : null);
            Skin(9, 9, frame, frame, skin => skin with { ShadowOnly = frame is 2 or 3 });
            Skin(10, 10, .5f * frame, 2f * frame);
        }

        /// <summary>Draws a mesh of its own, which can be gone again before the frame is prepared.</summary>
        internal void DrawSpare(int frame, bool unload)
        {
            var mesh = _spare ??= _scene.LoadSkinnedMesh(_fourBones);
            Skin(11, 11, frame, frame, skin => skin with { Mesh = mesh });
            if (!unload) return;
            _scene.UnloadSkinnedMesh(mesh);
            _spare = null;
        }

        static SkinnedInstanceDraw Eroding(SkinnedInstanceDraw skin) =>
            skin with { Dissolve = .4f, DissolveEdgeWidth = .08f, DissolveEdgeColor = Edge };

        void Skin(int spot, ulong key, float slide, float bend, Func<SkinnedInstanceDraw, SkinnedInstanceDraw>? edit = null,
            SkinnedGltfMesh? source = null)
        {
            var skin = new SkinnedInstanceDraw(_plain, Matrix4x4.CreateRotationY(spot * .7f) *
                World((spot % 4 - 1.5f) * 1.4f + .15f * slide, 0f, (spot / 4 - 1f) * 1.4f - .05f * slide))
            {
                Tint = new Color(.9f - spot % 3 * .3f, .3f + spot % 4 * .2f, .2f + spot % 5 * .17f),
                Material = new Material(new Color(.05f * (spot % 2), 0f, .1f), .4f, 24f),
                Motion = key == 0 ? MotionKey.None : MotionKey.From(key),
            };
            _scene.DrawSkinned(edit?.Invoke(skin) ?? skin, MotionTestScene.Bent(source ?? _fourBones, .08f * spot + .07f * bend));
        }

        Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_site + new Vector3(x, y, z));
    }
}
