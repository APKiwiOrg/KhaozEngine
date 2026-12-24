using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererHighlightTests(ITestOutputHelper output)
{
    const int Width = 160, WideWidth = 208, Height = 112, FewHulls = 4, ManyHulls = 7;

    // The third frame outgrows the four slots of a first buffer.
    [NativeRendererCandidateTheory]
    [InlineData("ldr")]
    [InlineData("bloom")]
    [InlineData("msaa")]
    [InlineData("motion")]
    [InlineData("resolved")]
    [InlineData("upscaled")]
    [InlineData("origin")]
    [InlineData("later view")]
    public void HullsMatchManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool later = row == "later view", repeatCompared = false;
        string name = "silhouettes_" + row.Replace(' ', '_');
        var repeats = new Dictionary<Scene3D, RepeatView>();
        int observed = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new Stage(scene, row);
            return frame =>
            {
                if (later && frame == 1)
                {
                    // More hulls than the first view held, so the repeat grows the slots inside one Begin.
                    stage.DrawHulls(frame, FewHulls);
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                stage.Draw(frame, frame < 2 ? FewHulls : ManyHulls);
            };
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true, repeatRender: frame => later && frame == 1,
            shadows: new ShadowSettings { Mode = ShadowMode.Off }, compareBeforePixels: (managed, native, trace) =>
            {
                repeatCompared |= CompareRepeats(device, name + "_repeat", repeats, managed, native, WideWidth, Height, output);
                Assert.Equal(observed++ < 2 ? FewHulls : ManyHulls, PairedHighlights.CompareHulls(managed, native, trace));
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row is "motion" or "resolved" or "upscaled", native.TemporalActive);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());
            });
        Assert.Equal(later, repeatCompared);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("none for a frame")]
    [InlineData("mesh unloaded")]
    [InlineData("every mesh unloaded")]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("resized")]
    public void AFrameDrawsTheHighlightsManagedDraws(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int refused = 0;
        var unloaded = new List<int>();
        PairedRendererParity.Run(device, "highlights_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = new Stage(scene, "ldr");
            return frame =>
            {
                bool between = frame == 1;
                unloaded.Clear();
                if (between && path is "dropped" or "refused")
                {
                    stage.Draw(frame + 5, ManyHulls);
                    if (path == "refused") scene.DrawBillboard(Vector3.Zero, 1f, Color.White);
                    scene.PrepareFrame(Width, Height);
                    if (path == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        Refuse(device, scene, Width, Height, NativeRendererFeature.DisplayBillboards);
                        refused++;
                    }
                    scene.Begin();
                }
                if (between && path == "resized")
                {
                    scene.Post.RenderScale = RenderScale.FixedInternal;
                    (scene.Post.RenderWidth, scene.Post.RenderHeight) = (120, 84);
                }
                stage.Draw(frame, between && path is "none for a frame" or "every mesh unloaded" ? 0 : FewHulls);
                if (between && path is "mesh unloaded" or "every mesh unloaded") unloaded.AddRange(stage.DrawUnloadedHulls());
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true,
            shadows: new ShadowSettings { Mode = ShadowMode.Off }, compareBeforePixels: (managed, native, trace) =>
                PairedHighlights.CompareHulls(managed, native, trace, [.. unloaded]));
        Assert.Equal(path == "refused" ? 1 : 0, refused);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("hull")]
    [InlineData("hull queue")]
    public void HighlightFixturesHoldOnNative(string fixture)
    {
        var hulls = new SilhouetteGoldenTests();
        SkinnedFixturePreview.HoldOnNative("highlight_" + fixture.Replace(' ', '_'), fixture switch
        {
            "hull" => hulls.Golden3D_Silhouette_BoxHull,
            "hull queue" => hulls.Begin_clears_the_silhouette_queue,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);
    }

    internal sealed class Stage
    {
        static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
        static readonly Color[] Rims = [new(.9f, .2f, .15f, 1f), new(.2f, .5f, 1f, .6f), new(1f, .8f, .1f, .8f)];

        readonly Scene3D _scene;
        readonly Vector3 _origin;
        readonly MeshHandle _floor, _box, _cone;

        internal Stage(Scene3D scene, string row)
        {
            _scene = scene;
            var post = scene.Post;
            if (row is "resolved" or "upscaled")
                NativeRendererResolveTests.Resolving(scene, row == "upscaled" ? TemporalUpscale.Performance : TemporalUpscale.Native);
            else
            {
                post.UseSmoothPreset();
                post.RenderScale = RenderScale.MatchViewport;
                post.Background = BackgroundMode.Solid;
                post.Quality.AntiAliasing = row == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            }
            scene.ForceTemporalForTests = row == "motion";
            _origin = row == "origin" ? FarOrigin : Vector3.Zero;
            scene.RenderOrigin = _origin;
            post.Hdr.Enabled = row != "ldr";
            post.Bloom.Enabled = row == "bloom";
            scene.Camera.Azimuth = .55f;
            _floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
            _cone = scene.LoadMesh(MeshPrimitives.Cone(.6f, 1.2f, 7));
        }

        internal void Draw(int frame, int hulls)
        {
            _scene.Camera.Frame(_origin + new Vector3(frame * .05f, .5f, 0f), new Vector3(5f, 2f, 5f));
            _scene.EffectTimeSeconds = frame / 30f;
            _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
            for (int i = 0; i < ManyHulls; i++)
            {
                var model = new RigidInstanceDraw(Mesh(i), Placement(i, frame))
                {
                    Tint = new Color(.3f + i % 3 * .2f, .4f, .6f - i % 4 * .1f), Motion = MotionKey.From((ulong)i + 1),
                };
                _scene.Draw(i % 4 == 3 ? model with { Dissolve = .45f, DissolveEdgeWidth = .08f, DissolveEdgeColor = Color.White } : model);
            }
            // Hides one side of the first two targets and of their hulls.
            _scene.Draw(_box, Matrix4x4.CreateScale(.4f, 1.8f, .4f) * World(.9f, .8f, 1.3f), new Color(.1f, .3f, .8f));
            DrawHulls(frame, hulls);
        }

        /// <summary>Draws hulls of two widths, of which each second one lies over the one before.</summary>
        internal void DrawHulls(int frame, int count)
        {
            for (int i = 0; i < count; i++)
                _scene.DrawMeshSilhouette(Mesh(i), Placement(i, frame), Rims[i % Rims.Length], i % 2 == 0 ? .05f : .16f);
        }

        /// <summary>Draws two hulls of a mesh that is gone before the frame is prepared, and returns their places in the queue.</summary>
        internal int[] DrawUnloadedHulls()
        {
            int first = _scene.SilhouetteDrawCount;
            var mesh = _scene.LoadMesh(MeshPrimitives.Box(.7f));
            for (int i = 0; i < 2; i++) _scene.DrawMeshSilhouette(mesh, World(i, 1.5f, 0f), Rims[i], .1f);
            _scene.UnloadMesh(mesh);
            return [first, first + 1];
        }

        MeshHandle Mesh(int index) => index % 3 == 2 ? _cone : _box;

        Matrix4x4 Placement(int index, int frame) => Matrix4x4.CreateScale(.7f + index % 3 * .15f)
            * Matrix4x4.CreateRotationY(.4f * index + .06f * frame)
            * World((index / 2 - 1.2f) * 1.3f + index % 2 * .55f, .5f + .04f * frame, .5f - index % 2 * .6f);

        Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));
    }
}
