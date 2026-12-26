using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;
using Feature = KhaozEngine.Render3D.NativeRendererFeature;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererDebugEffectsTests(ITestOutputHelper output)
{
    const int Width = 151, Height = 105;
    internal const string FillFixture = nameof(GoldenSnapshotTests.Golden3D_FilledOverlay);

    readonly record struct FirstView(RepeatView Shot, byte[] Fills, byte[] DepthLines);

    [NativeRendererCandidateTheory]
    [InlineData(FillFixture)]
    public void FillsMatchManagedAndGolden(string fixture)
    {
        using var gpu = OpenCandidate();
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                byte[] final = [];
                PairedRendererParity.Run(gpu.GpuDevice, "scene3d_fill", width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, compareGolden: false, frames: frames, shadows: shadows, compareEveryFrame: true,
                    compareBeforePixels: CompareVertices, captureComparison: pixels => final = pixels);
                GoldenCompare.AssertAgainstFamily("scene3d_fill", final, width, height, gpu.GpuDevice.Backend);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("ldr")]
    [InlineData("hdr and ambient occlusion")]
    [InlineData("msaa")]
    [InlineData("supersampled")]
    [InlineData("temporal upscale")]
    [InlineData("combined")]
    public void DebugEffectsMatchManagedOnEveryOutput(string route)
    {
        using var gpu = OpenCandidate();
        bool temporal = route is "temporal upscale" or "combined";
        bool occlusion = route is "hdr and ambient occlusion" or "combined";
        bool water = route is "msaa" or "combined";
        var origin = route == "combined" ? new Vector3(180000, 32, -260000) : Vector3.Zero;
        PairedRendererParity.Run(gpu.GpuDevice, "debug_effects_" + route.Replace(' ', '_'), Width, Height, scene =>
        {
            var draw = SetUp(scene, origin, water);
            scene.Post.Hdr.Enabled = route != "ldr";
            scene.Post.Bloom.Enabled = scene.Post.Hdr.Enabled;
            scene.Post.AmbientOcclusion.Enabled = occlusion;
            scene.Post.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal
                : route == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            scene.Post.Temporal.Upscale = TemporalUpscale.Quality;
            if (route == "supersampled") scene.Post.Supersample = 2f;
            return frame =>
            {
                if (route == "msaa")
                    scene.Post.Hdr.Enabled = scene.Post.Bloom.Enabled = frame < 3;
                draw(frame, frame != 2, frame >= 4);
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true, compareBeforePixels: CompareVertices,
            verifyFrame: scene =>
            {
                Assert.Equal(route == "msaa" ? 4 : 1, scene.RenderTargetSampleCount);
                Assert.Equal(temporal, scene.TemporalActive);
                Assert.Equal(occlusion ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    scene.EffectiveAmbientOcclusion);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("second view")]
    public void DebugQueuesFollowTheViewThatRecords(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool later = path == "second view";
        var firstViews = new Dictionary<Scene3D, FirstView>();
        PairedRendererParity.Run(device, "debug_effects_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var draw = SetUp(scene, Vector3.Zero, water: false);
            return frame =>
            {
                if (frame != 1)
                {
                    draw(frame, true, false);
                    return;
                }

                if (later) scene.Begin();
                if (path == "refused") RefusedNativeView.Request(scene);
                draw(frame, true, true);
                scene.PrepareFrame(Width, Height);
                if (later)
                {
                    var shot = RecordRepeat(device, scene, Width, Height);
                    firstViews[scene] = new(shot,
                        ReadFirstViewVertices(scene, KHAOZ_RENDER_BLOCK_DISPLAY_FILLS, KHAOZ_RENDER_IMAGE_DISPLAY_FILLS),
                        ReadFirstViewVertices(scene, KHAOZ_RENDER_BLOCK_DEPTH_LINES, KHAOZ_RENDER_IMAGE_DEPTH_LINES));
                    scene.Camera.Frame(Vector3.Zero, new Vector3(6, 3, 4));
                    DrawQueues(scene, Vector3.UnitZ, grown: true);
                    return;
                }

                if (path == "refused") RefusedNativeView.Refuse(device, scene, scene.LastFrameRenderer, Width, Height);
                scene.Begin();
                draw(frame, false, false);
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true, repeatRender: frame => later && frame == 1,
            compareBeforePixels: (managed, native, trace) =>
            {
                CompareVertices(managed, native, trace);
                if (firstViews.Count == 0) return;
                Assert.True(firstViews.Remove(managed, out var expected));
                Assert.True(firstViews.Remove(native, out var actual));
                PairedPixelComparison.RequireMatchingPackets(expected.Shot.Digest, actual.Shot.Digest);
                Assert.Equal(expected.Fills, actual.Fills);
                Assert.Equal(expected.DepthLines, actual.DepthLines);
                PairedPixelComparison.AssertWithinBar(expected.Shot.Digest, actual.Shot.Digest,
                    expected.Shot.Pixels, actual.Shot.Pixels, Width, Height, "debug_effects_first_view",
                    GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output);
            });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("wire occlusion")]
    [InlineData("fill over grading")]
    public void DebugFixturesHoldOnNative(string fixture)
    {
        const string variable = "KE_RENDERER";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "native");
        try
        {
            if (fixture == "wire occlusion")
                new DebugWireVolumeGpuTests().Depth_tested_volume_is_occluded_by_geometry_but_always_on_top_is_not();
            else
                new WorldLookGoldenTests().GradingUsesTrilinearDisplayCoordinatesAndKeepsTheBaselineAtIdentityAndZero();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    internal static Action<int, bool, bool> SetUp(Scene3D scene, Vector3 origin, bool water)
    {
        scene.RenderOrigin = origin;
        scene.Camera.Frame(origin + new Vector3(0, .5f, 0), new Vector3(6, 4, 5));
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Background = BackgroundMode.Sky;
        post.Water.SwellAmplitude = 0f;
        post.Water.FootprintSamples = 0f;
        var box = scene.LoadMesh(MeshPrimitives.Box(1.6f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(8f, .1f));
        return (frame, effects, grow) =>
        {
            scene.EffectTimeSeconds = .25f * frame;
            scene.Draw(floor, Matrix4x4.CreateTranslation(origin - Vector3.UnitY), new Color(.3f, .33f, .4f));
            var glowing = Material.Glowing(new Color(3f, 1f, .3f));
            scene.Draw(box, Matrix4x4.CreateTranslation(origin + new Vector3(.2f, .1f, .25f)), Color.White, glowing);
            if (water) scene.DrawWater(new WaterPlane(origin.X, origin.Y - .35f, origin.Z + 1.5f, 2.5f, 2.5f));
            if (!effects) return;
            DrawQueues(scene, origin, grow);
            scene.DebugLine(origin + new Vector3(-1.7f, .12f, .9f), origin + new Vector3(1.7f, .12f, .9f),
                new Color(.95f, .9f, .1f));
        };
    }

    internal static void DrawQueues(Scene3D scene, Vector3 origin, bool grown, bool fills = true, bool lines = true)
    {
        var center = origin + new Vector3(.2f, .1f, .25f);
        if (lines)
        {
            scene.DebugWireSphere(center, 1.13f, new Color(.1f, 1f, .25f, .6f), segments: 8);
            var far = origin + new Vector3(0, 1.3f, 0);
            var forward = scene.Camera.Forward;
            scene.DebugWireCircle(far - forward * .5f, forward, .6f, new Color(0f, .5f, 1f, .4f), segments: 12);
            scene.DebugWireCircle(far + forward * .5f, forward, .6f, new Color(1f, .1f, .4f, .65f), segments: 12);
        }
        if (fills)
        {
            scene.DebugFilledQuad(center + new Vector3(.3f, -.2f, .6f), 1.05f, new Color(.9f, .3f, .1f, .55f));
            scene.DebugFilledCircle(center + new Vector3(-.5f, -.15f, .9f), Vector3.UnitY, .8f,
                new Color(.1f, .3f, 1f, .6f), segments: 24);
        }
        if (!grown) return;
        var ripple = origin + new Vector3(1.2f, .4f, 1.6f);
        if (lines)
            scene.DebugWireSphere(ripple, .8f, new Color(.85f, .2f, .5f, .5f), segments: 45);
        if (fills)
            scene.DebugFilledCircle(ripple, Vector3.UnitY, .7f, new Color(.5f, .8f, .05f, .6f), segments: 100);
    }

    static byte[] ReadFirstViewVertices(Scene3D scene, khaoz_render_block_kind kind, khaoz_render_image_kind image)
    {
        if (scene.LastFrameRenderer == RendererKind.Managed)
        {
            var packet = scene.LastManagedFramePacket;
            var block = NativeFrameSettingsTests.Block(packet, kind);
            return packet.Slice((int)block.offset, (int)block.size).ToArray();
        }
        var bytes = new byte[scene.CopyNativePackedImage(image, [])];
        Assert.Equal(bytes.Length, scene.CopyNativePackedImage(image, bytes));
        return bytes;
    }

    internal static void CompareVertices(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        Compare(KHAOZ_RENDER_BLOCK_DISPLAY_FILLS, KHAOZ_RENDER_IMAGE_DISPLAY_FILLS, Feature.DisplayFills, managed.FillVertexCount);
        Compare(KHAOZ_RENDER_BLOCK_DEPTH_LINES, KHAOZ_RENDER_IMAGE_DEPTH_LINES, Feature.DepthLines, managed.DepthLineVertexCount);

        void Compare(khaoz_render_block_kind blockKind, khaoz_render_image_kind image, Feature feature, int count)
        {
            Assert.Equal(count > 0, NativeFrameCensusTests.RequiresFeature(managed, feature));
            var packet = managed.LastManagedFramePacket;
            var blocks = NativeFrameSettingsTests.Blocks(packet).ToArray();
            Assert.Equal(count * 28, native.CopyNativePackedImage(image, []));
            if (count == 0)
            {
                Assert.DoesNotContain(blocks, block => block.kind == (uint)blockKind);
                return;
            }

            var row = Assert.Single(blocks, block => block.kind == (uint)blockKind);
            var expected = packet.Slice((int)row.offset, (int)row.size).ToArray();
            Assert.Contains(trace.Uploads, upload => upload.Data is { } payload && payload.AsSpan().SequenceEqual(expected));
            var actual = new byte[expected.Length];
            Assert.Equal(expected.Length, native.CopyNativePackedImage(image, actual));
            Assert.Equal(expected, actual);
        }
    }
}
