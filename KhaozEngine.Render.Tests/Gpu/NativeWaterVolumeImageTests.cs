using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeWaterVolumeImageTests(ITestOutputHelper output)
{
    const int Width = 64, Height = 36;
    static readonly Vector3 Slanted = Vector3.Normalize(new Vector3(-.15f, -.07f, -1f));
    internal static readonly Vector3 FarOut = new(4194304f, 0f, -4194304f);

    internal readonly record struct View(Vector3 Eye, Vector3 Forward, Matrix4x4 Projection, Vector3 Origin = default, Vector3? Up = null);

    [NativeRendererCandidateTheory]
    [InlineData("rivers")]
    [InlineData("oceans")]
    [InlineData("capacity")]
    [InlineData("edges")]
    [InlineData("camera sweep")]
    public void TheImageEqualsTheManagedBuildersWordForWord(string set)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var water = scene.Post.Water;
        (water.SwellAmplitude, water.UnderwaterSunlight, water.UnderwaterPenumbraPerMetre) = (0f, true, .03f);
        water.AbsorptionPerMetre = new(.1f, .2f, .3f);
        var grid = new ClusterFrameGrid();
        // One builder and one scene for the whole set, so nothing of a frame may stay for the next.
        var builder = new WaterVolumeClusterBuilder();
        int frames = 0, blind = 0, records = 0, dropped = 0, references = 0, overflowed = 0, counted = 0, lost = 0;
        foreach (var (view, bodies) in Frames(set))
        {
            var camera = new Camera(view);
            scene.CameraOverride = camera;
            scene.RenderOrigin = view.Origin;
            scene.Begin();
            foreach (var body in bodies)
                scene.DrawWater(new WaterPlane(body.CenterX + view.Origin.X, body.SurfaceY + view.Origin.Y, body.CenterZ + view.Origin.Z,
                    body.HalfExtentX, body.HalfExtentZ, floorY: body.FloorY + view.Origin.Y));
            scene.PrepareFrame(Width, Height);

            var latched = scene.CurrentFrameView;
            if (!grid.TryPrepare(GpuClip.Correct(latched.JitteredViewProjection, device.Capabilities), camera.Eye - view.Origin,
                camera.Forward, latched.Projection, view.Origin))
            {
                Assert.True(Image(scene).IsEmpty);
                Assert.Equal([grid.Depth, grid.CameraForward], FrameWords(scene).ToArray());
                blind++;
                continue;
            }
            builder.Build(Records(scene.RelativeWaterPlanes(), water), grid);

            var words = Image(scene);
            var expected = builder.Image.AsSpan(0, builder.UsedUIntCount);
            int first = expected.CommonPrefixLength(words);
            Assert.True(first == expected.Length && first == words.Length,
                $"{set} frame {frames} differs at word {first} of {expected.Length}, native has {words.Length}.");
            Assert.Equal([grid.Depth, grid.CameraForward with { W = builder.RecordCount }], FrameWords(scene).ToArray());
            if (set == "capacity" && builder.DroppedRecords + builder.OverflowedClusters > 0)
            {
                _ = NativeRendererMotionTests.RecordRepeat(device, scene, Width, Height);
                Assert.Equal(new WaterVolumeClusterDiagnostics(builder.RecordCount, builder.DroppedRecords, builder.ReferenceCount,
                    builder.OverflowedClusters), scene.WaterVolumeClusters);
                (counted, lost) = (counted + builder.OverflowedClusters, lost + builder.DroppedRecords);
            }
            (frames, records, dropped) = (frames + 1, records + builder.RecordCount, dropped + builder.DroppedRecords);
            (references, overflowed) = (references + builder.ReferenceCount, overflowed + builder.OverflowedClusters);
        }
        output.WriteLine($"{set}: {frames} frames and {blind} without a grid, {frames * WaterVolumeClusterBuilder.ClusterCount} clusters, {records} records " +
            $"({dropped} dropped), {references} references, {overflowed} overflowed clusters, fused {NativeFrameMath.FusedTransforms}.");
        Assert.True(references > 0 && blind <= frames / 10);
        Assert.Equal(set is "capacity" or "oceans" or "camera sweep", overflowed > 0);
        Assert.Equal(set == "capacity" ? 4 : 0, dropped);
        if (set == "capacity") Assert.Equal((overflowed, dropped), (counted, lost));
        CheckValidation(device);
    }

    static IEnumerable<(View View, WaterPlane[] Bodies)> Frames(string set) => set switch
    {
        "rivers" => Rivers(),
        "oceans" => Oceans(),
        "capacity" => Capacity(),
        "edges" => Edges(),
        _ => Sweep(),
    };

    static IEnumerable<(View, WaterPlane[])> Rivers()
    {
        foreach (var origin in (Vector3[])[Vector3.Zero, FarOut])
            foreach (bool perspective in (bool[])[true, false])
            {
                var random = new Random(158803);
                // An asymmetric projection stands for the jitter of the raster matrix.
                var projection = perspective ? Perspective(MathF.PI / 2f, 1f, 200f) with { M31 = .007f, M32 = -.003f }
                    : Matrix4x4.CreateOrthographic(48f, 27f, -2f, 200f) with { M41 = .007f, M42 = -.003f };
                Vector3 eye = new(3f, 2f, 5f);
                Matrix4x4.Invert(Matrix4x4.CreateLookAt(eye, eye + Slanted, Vector3.UnitY), out var inverseView);
                var bodies = new WaterPlane[128];
                for (int i = 0; i < bodies.Length; i++)
                {
                    float depth = Between(random, 4f, 170f), width = perspective ? depth * .65f : 12f;
                    var centre = Vector3.Transform(new Vector3(Between(random, -width, width),
                        Between(random, -width * .5f, width * .5f), -depth), inverseView);
                    Vector3 half = new(Between(random, .5f, 8f), Between(random, .5f, 8f), Between(random, .5f, 8f));
                    bodies[i] = Body(centre - half, centre + half, bottomless: i % 13 == 0);
                }
                yield return (new(eye, Slanted, projection, origin), bodies);
            }
    }

    static IEnumerable<(View, WaterPlane[])> Oceans()
    {
        var ocean = Body(new(-50000f, -100f, -50000f), new(50000f, 2f, 50000f), bottomless: true);
        foreach (bool perspective in (bool[])[true, false])
        {
            var random = new Random(300);
            WaterPlane[] ponds = [ocean, .. Enumerable.Range(0, 300).Select(_ =>
            {
                float depth = Between(random, 5f, 170f), width = perspective ? depth * .55f : 12f;
                return Around(new(Between(random, -width, width), Between(random, -6f, 1f), -depth), .4f);
            })];
            yield return (new(new(3f, 2f, 5f), Slanted, perspective ? Perspective(MathF.PI / 2f, 1f, 200f)
                : Matrix4x4.CreateOrthographic(48f, 27f, -2f, 200f)), ponds);
        }
        foreach (bool bottomless in (bool[])[false, true])
            foreach (var forward in (Vector3[])[-Vector3.UnitZ, Vector3.Normalize(new Vector3(0f, -.1f, -1f))])
            {
                WaterPlane[] river = [ocean, .. Enumerable.Range(0, 300).Select(i =>
                {
                    float x = (i % 30 - 14.5f) * .2f, z = -2f - i / 30;
                    return Body(new(x - .04f, -1.2f, z - .04f), new(x + .04f, .2f, z + .04f), bottomless);
                })];
                yield return (new(Vector3.Zero, forward, Perspective(MathF.PI / 2f, 1f, 100000f)), river);
            }
    }

    static IEnumerable<(View, WaterPlane[])> Capacity()
    {
        View view = new(Vector3.Zero, -Vector3.UnitZ, Matrix4x4.CreateOrthographic(32f, 18f, 1f, 25f));
        WaterPlane box = Around(new(0f, 0f, -2f), 1f), one = Around(new(1f, 0f, -2f), 1f);
        yield return (view, Repeated(box, 32));
        yield return (view, Repeated(box, 33));
        yield return (view, [one]);
        yield return (view, Repeated(Around(Vector3.Zero, 100f), 33));
        yield return (view, [one]);
        // Two bodies with air between them, one that never overlaps the grid and one whose edges are swapped.
        yield return (view, [Body(new(0f, .5f, -3f), new(2f, 4f, -1f)), Body(new(0f, -4f, -3f), new(2f, -.5f, -1f)),
            Body(new(900f, 0f, -3f), new(901f, 1f, -2f)), Body(new(1f, -1f, -3f), new(-1f, 1f, -1f))]);
        // A scene takes these planes, and only the bounds that are no number keep a body out of the clusters.
        yield return (view, [new(0f, 1f, -2f, float.PositiveInfinity, 1f, floorY: -1f), new(0f, float.PositiveInfinity, -2f, 1f),
            new(float.NaN, 1f, -2f, 1f), new(0f, float.NaN, -2f, 1f), new(float.PositiveInfinity, 1f, -2f, float.PositiveInfinity, 1f)]);
        var crowd = Enumerable.Range(0, 4100).Select(i => Body(new(1000f + i, 0f, -3f), new(1001f + i, 1f, -2f))).ToArray();
        Array.Fill(crowd, Body(new(0f, 0f, -3f), new(2f, 1f, -2f)), 4095, 5);
        yield return (view, crowd);
        yield return (view, [Body(new(0f, -1f, -3f), new(2f, 1f, -1f), bottomless: true)]);
    }

    static IEnumerable<(View, WaterPlane[])> Edges()
    {
        View view = new(Vector3.Zero, -Vector3.UnitZ, Matrix4x4.CreateOrthographic(32f, 18f, 1f, 25f));
        yield return (view, [.. from depth in (float[])[1f, 25f, .999f, 25.001f, 5f, .9f, 25.1f] select Around(new(0f, 0f, -depth), 1e-4f)]);
        yield return (view, [.. from at in (Vector2[])[new(-16.00008f, 0f), new(16.00008f, 0f), new(0f, -9.00004f), new(0f, 9.00004f)]
            select Around(new(at, -2f), 1e-5f)]);
        var diagonal = Vector3.Normalize(new Vector3(-1f));
        yield return (new(Vector3.Zero, diagonal, Matrix4x4.CreateOrthographic(4f, 4f, 1f, 25f)),
            [.. from depth in (float[])[.9978f, 1f, 25f, 25.0022f] select Around(diagonal * depth, 1e-5f)]);
        yield return (new(Vector3.Zero, -Vector3.UnitZ, Perspective(MathF.PI / 2f, 1f, 25f)),
            [.. from at in (Vector2[])[new(-.87501f, .9978f), new(-1f, 25.0022f)] select Around(new(at.X * at.Y * (16f / 9f), 0f, -at.Y), 1e-5f)]);
        // The smallest froxels have no sound faces, and such a cluster keeps every candidate.
        yield return (new(Vector3.Zero, Slanted, Perspective(.02f, 1e-4f, 40f)), [Around(Vector3.Zero, .5f), Around(Slanted * 20f, 2f)]);
    }

    static IEnumerable<(View, WaterPlane[])> Sweep()
    {
        var random = new Random(20261224);
        for (int i = 0; i < 400; i++)
        {
            var forward = Vector3.Normalize(new Vector3(Between(random, -1f, 1f), Between(random, -.95f, .6f), Between(random, -1f, 1f)));
            float reach = MathF.Pow(10f, Between(random, 1f, 3.6f)), near = MathF.Pow(10f, Between(random, -1.5f, .5f));
            var projection = random.Next(3) == 0
                ? Matrix4x4.CreateOrthographic(reach * .4f, reach * .225f, -near, reach) with { M41 = Between(random, -.01f, .01f) }
                : Perspective(Between(random, .3f, 1.7f), near, reach) with { M31 = Between(random, -.01f, .01f), M32 = Between(random, -.01f, .01f) };
            var origin = random.Next(4) switch
            {
                0 => FarOut, 1 => new Vector3(random.Next(-40, 40), random.Next(-3, 3), random.Next(-40, 40)) * 128f, _ => Vector3.Zero,
            };
            Vector3 eye = new(Between(random, -90f, 90f), Between(random, -4f, 60f), Between(random, -90f, 90f));
            var bodies = new WaterPlane[random.Next(1, 48)];
            for (int body = 0; body < bodies.Length; body++)
            {
                float depth = reach * MathF.Pow(random.NextSingle(), 2f);
                var centre = eye + forward * depth + new Vector3(Between(random, -.5f, .5f), Between(random, -.3f, .3f), Between(random, -.5f, .5f)) * depth;
                float size = random.Next(12) == 0 ? 50000f : MathF.Pow(10f, Between(random, -1f, 1.8f));
                Vector3 half = new(size, Between(random, 0f, 12f), size * Between(random, .2f, 2f));
                bodies[body] = Body(centre - half, centre + half, bottomless: random.Next(4) == 0);
            }
            yield return (new(eye, forward, projection, origin), bodies);
        }
    }

    internal static Matrix4x4 Perspective(float fieldOfView, float near, float far) =>
        Matrix4x4.CreatePerspectiveFieldOfView(fieldOfView, 16f / 9f, near, far);

    static WaterPlane Body(Vector3 low, Vector3 high, bool bottomless = false)
    {
        Vector3 centre = (low + high) * .5f, half = (high - low) * .5f;
        return new(centre.X, high.Y, centre.Z, half.X, half.Z, floorY: bottomless ? null : low.Y);
    }

    static WaterPlane Around(Vector3 centre, float half) => Body(centre - new Vector3(half), centre + new Vector3(half));

    static WaterPlane[] Repeated(WaterPlane body, int count) => [.. Enumerable.Repeat(body, count)];

    internal static float Between(Random random, float low, float high) => low + (high - low) * random.NextSingle();

    static WaterVolumeRecord[] Records(ReadOnlySpan<WaterPlane> planes, WaterSettings water)
    {
        var records = new WaterVolumeRecord[planes.Length];
        for (int i = 0; i < records.Length; i++)
        {
            var plane = planes[i];
            var absorption = water.AbsorptionPerMetre;
            records[i] = new(plane.CenterX - plane.HalfExtentX, plane.CenterZ - plane.HalfExtentZ, plane.CenterX + plane.HalfExtentX,
                plane.CenterZ + plane.HalfExtentZ, plane.SurfaceY, plane.FloorY ?? float.MinValue,
                new(absorption.R, absorption.G, absorption.B), water.UnderwaterPenumbraPerMetre);
        }
        return records;
    }

    static ReadOnlySpan<uint> Image(Scene3D scene) => Image<uint>(scene, KHAOZ_RENDER_IMAGE_WATER_VOLUMES);

    static ReadOnlySpan<Vector4> FrameWords(Scene3D scene) => Image<Vector4>(scene, KHAOZ_RENDER_IMAGE_MODEL_FRAME).Slice(82, 2);

    internal static ReadOnlySpan<T> Image<T>(Scene3D scene, khaoz_render_image_kind kind) where T : unmanaged
    {
        var bytes = new byte[scene.CopyNativePackedImage(kind, [])];
        Assert.Equal(bytes.Length, scene.CopyNativePackedImage(kind, bytes));
        return MemoryMarshal.Cast<byte, T>(bytes);
    }

    // Looks along its direction before it moves to the origin, so a distant one rounds nothing but the eye.
    internal sealed class Camera(View view) : IIsoCamera3D, IRenderOriginAware
    {
        public Vector3 RenderOrigin { get; set; }
        public Vector3 Eye => view.Eye + view.Origin;
        public Vector3 Forward => view.Forward;
        public Matrix4x4 Projection => view.Projection;
        public Matrix4x4 View => At(view.Eye + (view.Origin - RenderOrigin));
        public Matrix4x4 ViewProjection => View * Projection;
        public Matrix4x4 AbsoluteViewProjection => Matrix4x4.CreateTranslation(-view.Origin) * At(view.Eye) * Projection;

        Matrix4x4 At(Vector3 eye) => Matrix4x4.CreateLookAt(eye, eye + view.Forward, view.Up ?? Vector3.UnitY);

        public bool WorldToScreen(Vector3 world, int viewportWidth, int viewportHeight, out Vector2 screenPixel)
        {
            screenPixel = default;
            return false;
        }
    }
}
