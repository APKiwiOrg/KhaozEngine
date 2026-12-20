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
            IScreenTransition transition = style == "solid"
                ? new HardBlink(.5f, 0f, .5f, new Color(.32f, .83f, .16f, .62f))
                : new CameraDissolve(0f, 1f);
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
            };
        }, output, compareGolden: false, frames: 7, compareEveryFrame: true, compareUploads: CompareUploads);
        CheckValidation(gpu.GpuDevice);
    }

    static void CompareUploads(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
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
