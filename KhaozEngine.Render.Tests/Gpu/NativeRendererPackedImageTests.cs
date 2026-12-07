using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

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
        var fixture = new GoldenSnapshotTests(output) { VerifyFirstRecord = CompareImages };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(fixture, name, alternate));
    }

    static void CompareImages(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> draw,
        ShadowSettings? shadows)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var kinds = Enum.GetValues<khaoz_render_image_kind>();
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
                Assert.True(expected.Length == bytes, $"Frame {frame}, {kind}: managed {expected.Length}, native {bytes} bytes.");
                if (bytes == 0) continue;

                var actual = new byte[bytes];
                Assert.Equal(bytes, scene.CopyNativePackedImage(kind, actual));
                int firstDifference = expected.AsSpan().CommonPrefixLength(actual);
                if (firstDifference != bytes)
                    throw new XunitException($"Frame {frame}, {kind}, byte {firstDifference}: expected {expected[firstDifference]:X2}, got {actual[firstDifference]:X2}.");
            }
        }

        throw new NativeGoldenCapture.Verified();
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

    sealed record ManagedFrame(ulong Digest, byte[][] Images);
}
