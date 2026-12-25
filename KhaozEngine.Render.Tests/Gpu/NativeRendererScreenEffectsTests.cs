using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererScreenEffectsTests(ITestOutputHelper output)
{
    sealed class AskedTransition(IScreenTransition inner, Action asked) : IScreenTransition
    {
        public TransitionPhase Phase => inner.Phase;
        public bool IsActive
        {
            get
            {
                asked();
                return inner.IsActive;
            }
        }
        public float Cover => inner.Cover;
        public ScreenTransitionStyle Style => inner.Style;
        public Color Color => inner.Color;
        public void Begin() => inner.Begin();
        public void Update(float dt, bool destinationReady) => inner.Update(dt, destinationReady);
        public event Action? Swapped { add => inner.Swapped += value; remove => inner.Swapped -= value; }
        public event Action? Completed { add => inner.Completed += value; remove => inner.Completed -= value; }
    }

    internal const string DistortionFixture = nameof(GoldenSnapshotTests.Golden3D_Distortion);

    [NativeRendererCandidateTheory]
    [InlineData(DistortionFixture)]
    public void DistortionMatchesManagedAndGolden(string fixture)
    {
        using var gpu = OpenCandidate();
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                PairedRendererParity.Run(gpu.GpuDevice, "scene3d_distortion", width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, frames: frames, shadows: shadows, compareEveryFrame: true, compareUploads: CompareUploads);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("field")]
    [InlineData("ldr")]
    [InlineData("wave4")]
    public void DistortionFollowsQueueAndPostRoute(string route)
    {
        using var gpu = OpenCandidate();
        bool combined = route == "wave4";
        bool filters = route != "field";
        PairedRendererParity.Run(gpu.GpuDevice, "distortion_" + route, 141, 93, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.BackgroundColor = new Color(.14f, .26f, .39f, 1f);
            post.Hdr.Enabled = route != "ldr";
            post.Outline = filters;
            post.Bloom.Enabled = filters;
            post.Quantize = filters;
            post.Dither = filters;
            post.Quality.AntiAliasing = combined ? AntiAliasing.Msaa(4, postFxaa: true)
                : filters ? AntiAliasing.Fxaa : AntiAliasing.Off;
            if (combined) post.IndirectDiffuse = IndirectDiffuseMode.Directional;
            scene.RenderOrigin = new Vector3(-8f, 1f, 5f);
            scene.Camera.Frame(Vector3.Zero, new Vector3(5f, 3f, 4f));
            var (pixels, w, h) = FlipbookTestSheets.Atlas(6, 6, 12);
            var floor = combined
                ? scene.LoadMesh(MeshPrimitives.Tile(12f, .1f), new GltfMaterialMaps(new DecodedImage(pixels, w, h),
                    new DecodedImage([141, 111, 252, 255], 1, 1), new DecodedImage([53, 82, 165, 255], 1, 1)))
                : scene.LoadMesh(MeshPrimitives.Tile(12f, .1f), scene.LoadTexture(pixels, w, h));
            var dissolve = new CameraDissolve(0f, 1f);
            return frame =>
            {
                scene.Draw(floor, Matrix4x4.CreateTranslation(.2f * frame, 0, 0));
                if (combined)
                {
                    scene.ScreenTransition = dissolve;
                    if (frame == 1) dissolve.Begin();
                    dissolve.Update(.32f, true);
                    scene.DebugLine(-Vector3.UnitX, Vector3.UnitX, Color.White);
                }
                if (frame == 2) return;
                scene.EffectTimeSeconds = .53f * frame;
                scene.ParticleSoftFade = frame == 0 ? -.5f : .8f;
                scene.DistortionQuality = frame is 1 or 3 ? DistortionQuality.Reduced : DistortionQuality.Full;
                scene.DrawDistortion(new DistortionSprite
                {
                    Position = new(.1f, .75f, -.2f), Size = 1.7f, Shape = DistortionShape.Heat,
                    ShapeParam = .52f, Strength = 2.5f, Seed = .73f, LifeNorm = .35f, Rotation = .74f,
                    SoftFadeScale = 1.4f,
                });
                scene.DrawDistortion(new DistortionSprite
                {
                    Position = new(.55f, .23f, .13f), Size = 1.45f, Shape = DistortionShape.Lens,
                    Strength = -1.6f, Orientation = ParticleOrientation.FlatGround, SoftFadeScale = -1f,
                });
            };
        }, output, compareGolden: false, frames: 5, compareEveryFrame: true,
            verifyFrame: scene => Assert.Equal(combined ? 4 : 1, scene.RenderTargetSampleCount),
            compareUploads: (managed, native, trace) =>
            {
                CompareUploads(managed, native, trace);
                NativeRendererPostTests.ComparePostUploads(gpu.GpuDevice, managed, native, trace, filters);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("solid")]
    [InlineData("frozen")]
    [InlineData("invalid")]
    [InlineData("draws when asked")]
    public void TransitionCoversDisplayLinesAndRetainsTheOrigin(string style)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, "transition_" + style, 80, 56, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.FixedInternal;
            post.RenderWidth = 160;
            post.RenderHeight = 112;
            post.MipFilterFixedInternalDownscale = true;
            post.Background = BackgroundMode.Solid;
            post.Hdr.Enabled = style != "solid";
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 3f, 4f));
            var box = scene.LoadMesh(MeshPrimitives.Box());
            IScreenTransition transition = style is "solid" or "draws when asked"
                ? new HardBlink(.5f, 0f, .5f, new Color(.32f, .83f, .16f, .62f))
                : new CameraDissolve(0f, 1f);
            Action? draw = null;
            if (style == "draws when asked") transition = new AskedTransition(transition, () =>
            {
                draw?.Invoke();
                draw = null;
            });
            scene.ScreenTransition = transition;
            return frame =>
            {
                post.BackgroundColor = new Color(.08f + frame * .09f, .32f, .73f - frame * .1f, 1f);
                scene.Draw(box, Matrix4x4.CreateTranslation(frame * .34f - 1, .33f, 0), Color.White);
                scene.DebugLine(new(-2, 0, 0), new(2, 0, 0), new Color(.8f, .13f, .03f, 1f));
                if (frame == (style == "invalid" ? 0 : 1)) transition.Begin();
                if (style != "solid" && frame is 3 or 5)
                {
                    scene.ClearScreenTransition();
                    scene.ScreenTransition = transition;
                    transition.Begin();
                }
                if (style == "invalid" && frame == 3) post.RenderWidth = 161;
                if (style == "invalid" && frame == 6) post.Hdr.Enabled = false;
                if (frame > 1 || style == "invalid") transition.Update(.25f, true);
                draw = () => scene.Draw(box, Matrix4x4.CreateTranslation(1.1f - frame * .2f, -.5f, .8f), new Color(.9f, .5f, .2f));
            };
        }, output, compareGolden: false, frames: 7, compareEveryFrame: true, compareUploads: CompareUploads);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("msaa")]
    [InlineData("mips")]
    [InlineData("bloom_after")]
    public void CrossfadeRequiresAnUnchangedResolvedSource(string change)
    {
        using var gpu = OpenCandidate();
        const int extent = 32;
        bool afterCapture = change == "bloom_after";
        int current = 0;
        byte[]? origin = null;
        PairedRendererParity.Run(gpu.GpuDevice, "crossfade_" + change, extent, extent, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.Background = BackgroundMode.Solid;
            post.RenderScale = change == "mips" ? RenderScale.FixedInternal : RenderScale.MatchViewport;
            post.RenderWidth = post.RenderHeight = 2 * extent;
            post.MipFilterFixedInternalDownscale = false;
            post.Hdr.Enabled = false;
            post.Bloom.Enabled = false;
            post.Quality.AntiAliasing = AntiAliasing.Off;
            var dissolve = new CameraDissolve();
            return frame =>
            {
                current = frame;
                post.BackgroundColor = frame == 0 ? new Color(.8f, .2f, .1f, 1f) : new Color(.1f, .2f, .9f, 1f);
                if (frame == 1)
                {
                    scene.ScreenTransition = dissolve;
                    dissolve.Begin();
                    if (change == "msaa") post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
                    if (change == "mips") post.MipFilterFixedInternalDownscale = true;
                    if (change == "bloom") post.Bloom.Enabled = true;
                }
                if (afterCapture && frame == 2) post.Bloom.Enabled = true;
                if (frame == 3)
                {
                    scene.ClearScreenTransition();
                    scene.ScreenTransition = dissolve;
                    dissolve.Begin();
                    if (afterCapture) post.Bloom.Enabled = false;
                }
            };
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true,
            verifyFrame: scene => Assert.Equal(change == "msaa" && current > 0 ? 4 : 1, scene.RenderTargetSampleCount),
            captureComparison: pixels =>
            {
                if (current == 0)
                {
                    Assert.Equal((byte)204, pixels[0]);
                    origin = pixels;
                }
                else if (ExpectFallback())
                    Assert.Equal(new byte[] { 0, 0, 0, 255 }, pixels[..4]);
                else if (current < 3)
                    Assert.Equal(origin, pixels);
                else
                    Assert.True(pixels[2] > 200);
            },
            compareUploads: (managed, native, trace) =>
            {
                CompareUploads(managed, native, trace);
                if (current == 0 || !ExpectFallback()) return;
                Assert.Empty(trace.TextureCopies);
                Assert.Equal(16, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_TRANSITION_SOLID, []));
            });
        CheckValidation(gpu.GpuDevice);

        bool ExpectFallback() => afterCapture ? current == 3 : current is 1 or 2;
    }

    [NativeRendererCandidateTheory]
    [InlineData("bloom", 1)]
    [InlineData("motion", 1)]
    [InlineData("size", 2)]
    public void DroppedPreparationEndsTheCrossfadeHistory(string change, int droppedBefore) =>
        DropAPreparationAroundACrossfade(change, droppedBefore, laterView: false);

    [NativeRendererCandidateTheory]
    [InlineData("bloom", 1)]
    [InlineData("size", 2)]
    public void DroppedLaterViewKeepsTheCrossfadeHistory(string change, int droppedBefore) =>
        DropAPreparationAroundACrossfade(change, droppedBefore, laterView: true);

    void DropAPreparationAroundACrossfade(string change, int droppedBefore, bool laterView)
    {
        using var gpu = OpenCandidate();
        const int extent = 32;
        int current = 0;
        byte[]? origin = null;
        string name = (laterView ? "crossfade_later_view_" : "crossfade_dropped_") + change;
        PairedRendererParity.Run(gpu.GpuDevice, name, extent, extent, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.Background = BackgroundMode.Solid;
            post.RenderScale = RenderScale.FixedInternal;
            post.RenderWidth = post.RenderHeight = extent;
            post.MipFilterFixedInternalDownscale = false;
            post.Hdr.Enabled = false;
            post.Bloom.Enabled = false;
            post.Quality.AntiAliasing = AntiAliasing.Off;
            var dissolve = new CameraDissolve();
            return frame =>
            {
                current = frame;
                post.BackgroundColor = frame == 0 ? new Color(.8f, .2f, .1f, 1f) : new Color(.1f, .2f, .9f, 1f);
                if (frame == droppedBefore)
                {
                    Change(true);
                    scene.PrepareFrame(extent, extent);
                    scene.Begin();
                    Change(false);
                }
                if (frame is 1 or 3)
                {
                    scene.ClearScreenTransition();
                    scene.ScreenTransition = dissolve;
                    dissolve.Begin();
                }
            };

            void Change(bool dropped)
            {
                if (change == "bloom") post.Bloom.Enabled = dropped;
                else if (change == "motion") scene.DebugView = dropped ? SceneDebugView.MotionVectors : SceneDebugView.None;
                else post.RenderWidth = post.RenderHeight = dropped ? 40 : extent;
            }
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true,
            repeatRender: frame => laterView && frame == droppedBefore,
            captureComparison: pixels =>
            {
                if (current == 0)
                {
                    Assert.Equal((byte)204, pixels[0]);
                    origin = pixels;
                }
                else if (ExpectFallback())
                    Assert.Equal(new byte[] { 0, 0, 0, 255 }, pixels[..4]);
                else if (current < 3)
                    Assert.Equal(origin, pixels);
                else
                    Assert.True(pixels[2] > 200);
            },
            compareUploads: (managed, native, trace) =>
            {
                CompareUploads(managed, native, trace);
                if (current == 0 || !ExpectFallback()) return;
                Assert.Empty(trace.TextureCopies);
                Assert.Equal(16, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_TRANSITION_SOLID, []));
            });
        CheckValidation(gpu.GpuDevice);

        bool ExpectFallback() => !laterView && current >= droppedBefore && current < 3;
    }

    internal static void CompareUploads(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        Compare(KHAOZ_RENDER_IMAGE_DISTORTION_FRAME, 192);
        Compare(KHAOZ_RENDER_IMAGE_DISTORTION_INSTANCES, null);
        Compare(KHAOZ_RENDER_IMAGE_DISTORTION_APPLY, 16);
        Compare(KHAOZ_RENDER_IMAGE_TRANSITION_SOLID, 16);
        Compare(KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE, 16);

        void Compare(khaoz_render_image_kind kind, int? size)
        {
            var buffer = managed.ManagedFrameUploadBuffer(kind);
            int bytes = native.CopyNativePackedImage(kind, []);
            if (bytes == 0)
            {
                Assert.DoesNotContain(trace.Uploads, upload => ReferenceEquals(upload.Buffer, buffer));
                return;
            }
            var expected = Assert.Single(trace.Uploads, upload => ReferenceEquals(upload.Buffer, buffer)).Data;
            Assert.Equal(size ?? expected!.Length, bytes);
            var actual = new byte[bytes];
            Assert.Equal(bytes, native.CopyNativePackedImage(kind, actual));
            Assert.Equal(expected, actual);
        }
    }
}
