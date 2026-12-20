using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererPackedImageTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_TexturedMesh), false)]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_PerspectiveOutline), false)]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_FixedAsymmetricScene), false)]
    [InlineData(nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene), false)]
    [InlineData(nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene), true)]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip), false)]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip), true)]
    [InlineData(nameof(GoldenSnapshotTests.DefaultPost_RendersUprightWithoutOutline), false)]
    public void PreparedImagesMatchManagedUploads(string name, bool alternate)
    {
        var shape = name switch
        {
            nameof(GoldenSnapshotTests.Golden3D_TexturedMesh) => new ImageShape(1, Starfield: true),
            nameof(GoldenSnapshotTests.Golden3D_PerspectiveOutline) => new ImageShape(3, Starfield: false),
            nameof(GoldenSnapshotTests.Golden3D_FixedAsymmetricScene) or
            nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene) =>
                new ImageShape(3, Starfield: true, LineVertices: 64),
            nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip) => new ImageShape(2, Starfield: false),
            nameof(GoldenSnapshotTests.DefaultPost_RendersUprightWithoutOutline) => new ImageShape(2, Starfield: true),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
        var fixture = new GoldenSnapshotTests(output)
        {
            VerifyFirstRecord = (width, height, setup, draw, shadows) =>
            {
                CompareImages(width, height, setup, draw, shadows, shape);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(fixture, name, alternate));
    }

    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RigidRowsMatchWhenSubmissionChangesBeforePrepare(bool releasedMesh)
    {
        var cut = InteriorCutShadowTests.Field();
        MeshHandle mesh = default;
        CompareImages(64, 48, scene =>
        {
            scene.Post.Starfield = false;
            mesh = scene.LoadMesh(MeshPrimitives.Box());
        }, (scene, _) =>
        {
            if (!releasedMesh) scene.InteriorCut = cut;
            scene.Draw(mesh, Matrix4x4.Identity);
            if (releasedMesh)
            {
                MeshHandle stale = mesh;
                scene.UnloadMesh(stale);
                mesh = scene.LoadMesh(MeshPrimitives.Box());
                Assert.Equal(stale.Index, mesh.Index);
                Assert.NotEqual(stale.Generation, mesh.Generation);
            }

            scene.Draw(new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(1, 0, 0))
            {
                CutInsideInteriors = !releasedMesh,
            });
            if (!releasedMesh)
            {
                Assert.True(scene.QueuedInstancesForTests[1].CutInsideInteriors);
                scene.InteriorCut = null;
            }
        }, shadows: null, new ImageShape(2, Starfield: false));
    }

    static void CompareImages(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> draw,
        ShadowSettings? shadows, ImageShape shape)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var kinds = Enum.GetValues<khaoz_render_image_kind>().Where(kind => kind <= KHAOZ_RENDER_IMAGE_POINT_CLUSTERS).ToArray();
        var managed = CaptureManaged(device, target, width, height, setup, draw, shadows, kinds);

        using var scene = new Scene3D(device, target.Outputs, shadows, renderer: RendererKind.Native);
        setup(scene);
        for (int frame = 0; frame < managed.Length; frame++)
        {
            scene.Begin();
            draw(scene, frame);
            scene.PrepareFrame(width, height);
            Assert.Equal(managed[frame].Digest, scene.LastNativePacketDigest);
            foreach (var kind in kinds)
            {
                byte[] expected = managed[frame].Images[(int)kind];
                int bytes = scene.CopyNativePackedImage(kind, []);
                int required = shape.Bytes(kind);
                Assert.True(expected.Length == required && bytes == required,
                    $"Frame {frame}, {kind}: expected {required}, managed {expected.Length}, native {bytes} bytes.");
                if (bytes == 0) continue;

                var actual = new byte[bytes];
                Assert.Equal(bytes, scene.CopyNativePackedImage(kind, actual));
                int firstDifference = expected.AsSpan().CommonPrefixLength(actual);
                if (firstDifference != bytes)
                    throw new XunitException($"Frame {frame}, {kind}, byte {firstDifference}: expected {expected[firstDifference]:X2}, got {actual[firstDifference]:X2}.");
            }
        }
    }

    static ManagedFrame[] CaptureManaged(IGpuDevice device, IGpuFramebuffer target, int width, int height,
        Action<Scene3D> setup, Action<Scene3D, int> draw, ShadowSettings? shadows, khaoz_render_image_kind[] kinds)
    {
        using var scene = new Scene3D(device, target.Outputs, shadows, renderer: RendererKind.Managed);
        using var list = new RecordingGpuCommandList(device.Factory.CreateCommandList()) { CapturePayloads = true };
        var frames = new ManagedFrame[2];
        try
        {
            setup(scene);
            scene.EnableManagedFrameDigestCapture();
            for (int frame = 0; frame < frames.Length; frame++)
            {
                list.Clear();
                scene.Begin();
                draw(scene, frame);
                scene.PrepareFrame(width, height);
                using (GpuRecording.Open(device, list.Inner, nameof(CaptureManaged)))
                    scene.RenderInternal(list, width, height, target);
                device.Submit(list.Inner);

                var uploads = new byte[(int)kinds[^1] + 1][];
                foreach (var kind in kinds)
                {
                    var buffer = scene.ManagedFrameUploadBuffer(kind);
                    var upload = list.Uploads.Where(upload => ReferenceEquals(upload.Buffer, buffer)).ToArray();
                    uploads[(int)kind] = upload.Length == 0 ? [] : Assert.Single(upload).Data!;
                }
                frames[frame] = new ManagedFrame(scene.LastManagedPacketDigest!.Value, uploads);
            }
            return frames;
        }
        finally
        {
            device.WaitForIdle();
        }
    }

    readonly record struct ImageShape(int RigidInstances, bool Starfield, int LineVertices = 0)
    {
        internal int Bytes(khaoz_render_image_kind kind) => kind switch
        {
            KHAOZ_RENDER_IMAGE_MODEL_FRAME => 1536,
            KHAOZ_RENDER_IMAGE_RIGID_INSTANCES => RigidInstances * 128,
            KHAOZ_RENDER_IMAGE_TONE => 16,
            KHAOZ_RENDER_IMAGE_EDGE => 64,
            KHAOZ_RENDER_IMAGE_FINAL => 16,
            KHAOZ_RENDER_IMAGE_STARFIELD => Starfield ? 32 : 0,
            KHAOZ_RENDER_IMAGE_DISPLAY_VIEW_PROJECTION => LineVertices > 0 ? 64 : 0,
            KHAOZ_RENDER_IMAGE_DISPLAY_LINES => LineVertices * 28,
            KHAOZ_RENDER_IMAGE_POINT_LIGHTS or KHAOZ_RENDER_IMAGE_POINT_CLUSTERS => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    sealed record ManagedFrame(ulong Digest, byte[][] Images);
}
