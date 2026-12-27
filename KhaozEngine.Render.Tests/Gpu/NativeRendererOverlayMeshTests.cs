using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererOverlayMeshTests(ITestOutputHelper output)
{
    const int SlotBytes = 256;
    const int LiveBytes = 128;
    const int Width = 151, Height = 105;

    [NativeRendererCandidateTheory]
    [InlineData("base")]
    [InlineData("msaa")]
    [InlineData("temporal")]
    public void OverlaySlotsAndPixelsMatchManagedThroughGrowth(string route)
    {
        using var gpu = OpenCandidate();
        int queued = 0;
        var origin = route == "temporal" ? new Vector3(180000, 32, -260000) : Vector3.Zero;
        PairedRendererParity.Run(gpu.GpuDevice, "overlay_mesh_" + route, Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, origin, water: false);
            scene.Post.Quality.AntiAliasing = route switch
            {
                "msaa" => AntiAliasing.Msaa(4),
                "temporal" => AntiAliasing.Temporal,
                _ => AntiAliasing.Off,
            };
            var early = scene.LoadMesh(ColoredBox(new Vector4(.1f, .65f, .95f, .42f), wide: false));
            var late = scene.LoadMesh(ColoredBox(new Vector4(.95f, .24f, .1f, .54f), wide: true));
            var retired = scene.LoadMesh(ColoredBox(new Vector4(.15f, 1f, .1f, .95f), wide: false));
            scene.UnloadMesh(retired);
            return frame =>
            {
                stage(frame, false, false);
                queued = 0;
                if (frame == 2) return;
                var center = origin + new Vector3(.7f, .3f, .75f);
                var towardCamera = -scene.Camera.Forward;
                var near = Matrix4x4.CreateTranslation(center + .65f * towardCamera);
                var far = Matrix4x4.CreateTranslation(center - .65f * towardCamera);
                scene.DrawOverlayMesh(early, near);
                scene.DrawOverlayMesh(retired, Matrix4x4.CreateTranslation(center));
                scene.DrawOverlayMesh(late, far);
                scene.DrawOverlayMesh(late, near);
                queued = 4;
                if (frame < 3) return;
                for (int i = 0; i < 12; i++)
                    scene.DrawOverlayMesh(early, Matrix4x4.CreateTranslation(center - 3f * towardCamera + new Vector3(.15f * i, .12f, 0f)));
                queued += 12;
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true,
            compareBeforePixels: (_, native, trace) => CompareSlots(native, trace, queued));
        CheckValidation(gpu.GpuDevice);
    }

    internal static GltfMesh ColoredBox(Vector4 color, bool wide)
    {
        var box = MeshPrimitives.Box(1.4f);
        var vertices = box.Vertices.Select(v => new ModelVertex(v.Position, v.Normal, color, v.Uv, v.Tangent)).ToArray();
        if (!wide) return new GltfMesh(vertices, box.Indices);
        const int first = ushort.MaxValue + 1;
        var extended = new ModelVertex[first + vertices.Length];
        vertices.CopyTo(extended, first);
        return new GltfMesh(extended, box.Indices32.Select(index => index + first).ToArray());
    }

    internal static void CompareSlots(Scene3D native, RecordingGpuCommandList trace, int count)
    {
        var actual = new byte[count * SlotBytes];
        Assert.Equal(actual.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_OVERLAY_MESHES, actual));
        if (count == 0) return;

        Assert.Single(trace.Uploads, upload => upload.Buffer.SizeInBytes >= (uint)actual.Length
            && upload.Data is { } bytes && LiveSlotsMatch(bytes, actual, count));
    }

    static bool LiveSlotsMatch(byte[] managed, byte[] native, int count)
    {
        if (managed.Length < native.Length) return false;
        for (int slot = 0; slot < count; slot++)
        {
            if (slot == count - 3) continue;
            if (!managed.AsSpan(slot * SlotBytes, LiveBytes).SequenceEqual(native.AsSpan(slot * SlotBytes, LiveBytes)))
                return false;
        }
        return true;
    }
}
