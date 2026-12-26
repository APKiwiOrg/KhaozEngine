using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererTextureEffectsTests(ITestOutputHelper output)
{
    const int Width = 151, Height = 105;
    const int SheetSide = 128;
    const int BillboardVertexBytes = 36;
    internal const string TexturedGolden = nameof(GoldenSnapshotTests.Golden3D_TexturedBillboard_DepthInterleaved);

    [NativeRendererCandidateTheory]
    [InlineData("mesh atlas and single level")]
    public void MeshMipPoliciesMatchManaged(string sceneName)
    {
        using var gpu = OpenCandidate();
        var pixels = SheetPixels();
        PairedRendererParity.Run(gpu.GpuDevice, sceneName.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, Vector3.Zero, water: false);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            var atlas = scene.LoadTexture(pixels, SheetSide, SheetSide, TextureMipPolicy.AtlasGrid(4, 4));
            var single = scene.LoadTexture(pixels, SheetSide, SheetSide, TextureMipPolicy.None);
            var a = scene.LoadMesh(MeshPrimitives.Box(.85f), atlas);
            var b = scene.LoadMesh(MeshPrimitives.Box(.85f), single);
            return frame =>
            {
                stage(frame, false, false);
                scene.Draw(a, Matrix4x4.CreateTranslation(-1.1f, .6f, .7f), Color.White);
                scene.Draw(b, Matrix4x4.CreateTranslation(1.3f, .55f, .7f), Color.White);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(TexturedGolden)]
    public void TexturedBillboardsMatchManagedAndGolden(string fixture)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const string golden = "scene3d_texbillboard";
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                byte[] final = [];
                PairedRendererParity.Run(device, golden, width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, compareGolden: false, frames: frames, shadows: shadows, compareEveryFrame: true,
                    compareBeforePixels: CompareRuns,
                    captureComparison: pixels => final = pixels);
                GoldenCompare.AssertAgainstFamily(golden, final, width, height, device.Backend);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("msaa")]
    [InlineData("combined temporal")]
    public void TexturedBillboardRunsMatchManagedAcrossFrames(string route)
    {
        using var gpu = OpenCandidate();
        bool combined = route == "combined temporal";
        var origin = combined ? new Vector3(180000, 32, -260000) : Vector3.Zero;
        PairedRendererParity.Run(gpu.GpuDevice, "textured_runs_" + route.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, origin, water: false);
            scene.Post.Quality.AntiAliasing = combined ? AntiAliasing.Temporal : AntiAliasing.Msaa(4);
            Scene3D.TextureHandle[] textures =
            [
                scene.LoadTexture(SheetPixels(), SheetSide, SheetSide, TextureMipPolicy.AtlasGrid(4, 4)),
                scene.LoadTexture([210, 15, 70, 200], 1, 1, TextureMipPolicy.None),
                scene.LoadTexture([231, 213, 29, 190], 1, 1),
                scene.LoadTexture([23, 213, 189, 240], 1, 1),
            ];
            var box = scene.LoadMesh(MeshPrimitives.Box(.85f), textures[0]);
            var overlay = scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.1f, .6f, 1f, .5f), wide: false));
            return frame =>
            {
                scene.Post.Atmosphere.Enabled = frame % 2 == 0;
                stage(frame, combined, frame >= 3);
                var overlayCenter = origin + new Vector3(.6f, .5f, 1.1f);
                var boxCenter = origin + new Vector3(-1.2f, .5f, .6f);
                if (combined && frame == 1)
                {
                    var view = scene.Camera.Forward;
                    var side = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, view));
                    boxCenter = overlayCenter - 2.2f * view + .64f * side;
                }
                scene.Draw(box, Matrix4x4.CreateTranslation(boxCenter), Color.White);
                if (combined)
                {
                    NativeRendererVertexEffectsTests.DrawVertexEffects(scene, origin);
                    scene.DrawOverlayMesh(overlay, Matrix4x4.CreateTranslation(overlayCenter));
                }

                if (frame == 2)
                {
                    scene.UnloadTexture(textures[3]);
                    return;
                }
                var center = origin + new Vector3(.35f, .5f, .6f);
                var forward = scene.Camera.Forward;
                var rect = new Vector4(.27f, .27f, .47f, .47f);
                scene.DrawBillboard(textures[1], center - 1.1f * forward, .7f, Color.White);
                scene.DrawBillboard(textures[0], center + 1.6f * forward, .35f, rect, Color.White);
                scene.DrawBillboard(textures[0], center - .8f * forward, .35f, rect, Color.White, BillboardBlend.Additive);
                scene.DrawBillboard(textures[2], center + .4f * forward, .72f, Color.White);
                scene.DrawBillboard(textures[1], center + 1.3f * forward, .67f, Color.White, BillboardBlend.Additive);
                if (frame < 2)
                    scene.DrawBillboard(textures[3], center - .65f * forward, .6f, Color.White);
                if (frame >= 3)
                    for (int i = 0; i < 46; i++)
                        scene.DrawBillboard(textures[0], center + new Vector3(.04f * i, -.22f, .05f),
                            .17f, rect, new Color(.6f, .4f, .3f, .15f));
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true,
            compareBeforePixels: CompareRuns);
        CheckValidation(gpu.GpuDevice);
    }

    internal static void CompareRuns(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        byte[] vertices = CopyImage(native, KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARDS);
        var runs = MemoryMarshal.Cast<byte, khaoz_render_textured_billboard_run>(
            CopyImage(native, KHAOZ_RENDER_IMAGE_TEXTURED_BILLBOARD_RUNS));
        Assert.Equal(native.TexturedBillboardCount * 6 * BillboardVertexBytes, vertices.Length);
        var expectedRuns = managed.RecordedManagedBillboardRuns;
        Assert.Equal(expectedRuns.Length, runs.Length);
        int upload = 0, consumed = 0;
        for (int i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            var expected = expectedRuns[i];
            Assert.Equal(((uint)expected.TexIndex + 1, (uint)expected.Blend, (uint)expected.Start * 6, (uint)expected.Count * 6),
                (run.texture_key, run.additive, run.first_vertex, run.vertex_count));
            int length = checked((int)run.vertex_count * BillboardVertexBytes);
            Assert.True(length > 0);
            int index = upload;
            while (index < trace.Uploads.Count && (trace.Uploads[index].Data is not { } bytes ||
                !vertices.AsSpan(consumed, length).SequenceEqual(bytes)))
                index++;
            Assert.InRange(index, upload, trace.Uploads.Count - 1);
            upload = index + 1;
            consumed += length;
        }
        Assert.Equal(vertices.Length, consumed);
    }

    static byte[] CopyImage(Scene3D scene, khaoz_render_image_kind kind)
    {
        var bytes = new byte[scene.CopyNativePackedImage(kind, [])];
        Assert.Equal(bytes.Length, scene.CopyNativePackedImage(kind, bytes));
        return bytes;
    }

    internal static byte[] SheetPixels()
    {
        var pixels = new byte[SheetSide * SheetSide * 4];
        for (int y = 0; y < SheetSide; y++)
            for (int x = 0; x < SheetSide; x++)
            {
                int texel = (y * SheetSide + x) * 4;
                pixels[texel] = (byte)(40 + 55 * (x / 32));
                pixels[texel + 1] = (byte)(40 + 55 * (y / 32));
                pixels[texel + 2] = (x + y) % 2 == 0 ? (byte)45 : (byte)215;
                pixels[texel + 3] = 220;
            }
        return pixels;
    }
}
