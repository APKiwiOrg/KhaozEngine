using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeWaterVolumeImageTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeWaterCausticImageTests(ITestOutputHelper output)
{
    const int Width = 64, Height = 36;

    readonly record struct Frame(View View, WaterPlane[] Planes, Vector3 Sun, Action<WaterSettings>? Scene = null, float Time = 0f);

    [NativeRendererCandidateTheory]
    [InlineData("arrangements")]
    [InlineData("camera sweep")]
    public void ThePlanEqualsTheManagedOneWordForWord(string set)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        // The plan reads the view without the jitter that a resolving frame draws with.
        scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        using var managed = new ManagedPlan(device.Capabilities);
        WaterCausticDiagnostics total = default;
        int frames = 0, blind = 0, idle = 0, orthographic = 0, unseen = 0, jittered = 0;
        long words = 0;
        foreach (var frame in Frames(set))
        {
            var (view, water) = (frame.View, new WaterSettings { UnderwaterCaustics = true, SwellAmplitude = 0f });
            frame.Scene?.Invoke(water);
            (scene.Post.Water, scene.Post.LightDirection, scene.EffectTimeSeconds) = (water, frame.Sun, frame.Time);
            scene.CameraOverride = new Camera(view);
            scene.RenderOrigin = view.Origin;
            scene.Begin();
            foreach (var plane in frame.Planes)
                scene.DrawWater(new WaterPlane(plane.CenterX + view.Origin.X, plane.SurfaceY + view.Origin.Y, plane.CenterZ + view.Origin.Z,
                    plane.HalfExtentX, plane.HalfExtentZ, look: plane.Look));
            scene.PrepareFrame(Width, Height);

            var (counts, slots, instances) = managed.Build(scene, view, frame);
            string at = $"{set} frame {frames}";
            Assert.Equal(counts.DrawnPlanes * (int)WaterCausticRenderer.SlotBytes, slots.Length);
            words += Compare(at + " slots", slots, Image<uint>(scene, KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS));
            words += Compare(at + " instances", instances, Image<uint>(scene, KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES));

            frames++;
            total = new(total.OptedInPlanes + counts.OptedInPlanes, total.DrawnPlanes + counts.DrawnPlanes, total.FftPlanes + counts.FftPlanes,
                total.OverflowPlanes + counts.OverflowPlanes, Math.Max(total.Layers, counts.Layers));
            var latched = scene.CurrentFrameView;
            if (counts.DrawnPlanes == 0) idle++;
            if (ClusterFrameGrid.IsOrthographic(latched.Projection)) orthographic++;
            if (!Matrix4x4.Invert(latched.ViewProjection, out _)) blind++;
            if (latched.JitteredViewProjection != latched.ViewProjection) jittered++;
            if (view.Forward.Y >= 0f && view.Eye.Y > frame.Planes.Max(plane => plane.SurfaceY)) unseen++;
        }
        output.WriteLine($"{set}: {frames} frames ({idle} without a body, {orthographic} orthographic, {blind} without an inverse, {unseen} that see no water, {jittered} jittered), " +
            $"{words} words of {total.DrawnPlanes} bodies out of {total}, fused {NativeFrameMath.FusedTransforms}.");
        Assert.True(total is { DrawnPlanes: > 0, OverflowPlanes: > 0, Layers: 4 } && idle > 0 && blind > 0 && jittered > frames / 2);
        if (set == "camera sweep") Assert.True(orthographic > 0 && unseen > 0 && idle < frames / 3);
        CheckValidation(device);
    }

    static int Compare(string image, ReadOnlySpan<byte> managed, ReadOnlySpan<uint> native)
    {
        var expected = MemoryMarshal.Cast<byte, uint>(managed);
        int first = expected.CommonPrefixLength(native);
        Assert.True(first == expected.Length && first == native.Length,
            $"{image} differ at word {first} of {expected.Length}, native has {native.Length}.");
        return first;
    }

    static IEnumerable<Frame> Frames(string set) => set == "arrangements" ? Arrangements() : Sweep();

    static IEnumerable<Frame> Arrangements()
    {
        WaterLook one = new(), other = new(), still = new() { CausticStrength = 0f }, dry = new() { UnderwaterCaustics = false };
        View down = new(new(0f, 10f, 0f), -Vector3.UnitY, Matrix4x4.CreateOrthographic(16f, 9f, .1f, 40f), Up: Vector3.UnitZ);

        yield return Down(Pond(-1f, 0f, 1f, one), Pond(1f, 0f, 1f, one));
        // Two looks with equal values stay two looks, and they need more than a quarter of a metre between them.
        foreach (float gap in (float[])[0f, .2f, .25f, .375f]) yield return Down(Pond(-1f, 0f, 1f, one), Pond(1f + gap, 0f, 1f, other));
        yield return Down(Pond(-1f, 0f, 1f), Pond(1f, 0f, 1f));
        yield return Down(Pond(-1f, 0f, 1f), Pond(1f, 0f, 1f, one));
        yield return Down(Pond(0f, 0f, 2f, one), Pond(1f, 0f, 2f, one), Pond(10f, 0f, 1f, other));
        yield return Down([.. Enumerable.Range(0, 5).Select(i => Pond(0f, i, 2f)), Pond(20f, 0f, 2f)]);
        yield return Down(Pond(0f, 0f, 50000f));
        // Edges on the patches of the window, whose corner stands at (-32, -32), and on both of its ends.
        yield return Down(Between(1f, 1f, 2f, 2f), Between(3.5f, 1f, 4.5f, 2f), Between(8f, 3.5f, 9f, 4.5f), Between(12f, 4f, 16f, 8f),
            Between(-3f, 20f, 0f, 24f), Between(-3f, 28f, .125f, 32f), Between(60f, 60f, 64f, 64f), Between(63.875f, 40f, 90f, 44f), Between(64f, 0f, 65f, 9f));
        yield return Down(Pond(0f, 0f, 0f), Pond(1000f, 0f, 1f), Pond(33f, 0f, 1f), new(4f, 0f, 0f, 1f, 0f), Pond(6f, 0f, 1f));
        yield return Down(Pond(0f, 0f, 0f));
        yield return Down(new(float.NaN, 0f, 0f, 1f), new(0f, float.PositiveInfinity, 0f, 1f), new(0f, 0f, 0f, float.PositiveInfinity),
            new(float.MaxValue, 0f, 0f, float.MaxValue), Pond(3f, 0f, 1f));
        yield return Down(Pond(0f, 0f, 2f, still), Pond(0f, 0f, 2f, dry), Pond(0f, 0f, 2f, one));
        yield return Down(Pond(0f, 0f, 2f, still));
        yield return Down(Pond(10000f, 0f, 1f), Pond(20000f, 0f, 1f), Pond(30000f, 0f, 1f));
        foreach (float elevation in (float[])[0f, -5f, .5f, 89f])
            yield return new(down, [Pond(0f, 0f, 2f), Pond(0f, 1f, 2f, one)], Sun(elevation, 40f));
        foreach (float mean in (float[])[2f, 10f, .01f, 0f])
            yield return Down(Pond(0f, 0f, 2f, new() { AbsorptionPerMetre = new Color(mean * .5f, mean, mean * 1.5f, 0f), CausticStrength = 7f }));
        yield return Down(Pond(0f, 0f, 2f), Pond(10f, 0f, 2f, new() { WaterColumnLight = false, AbsorptionPerMetre = new Color(.1f, .2f, .3f, 0f) }))
            with { Scene = water => (water.WaterColumnLight, water.Clarity, water.WaterColor) = (true, 4f, new Color(.1f, .5f, .3f)) };
        yield return Down(Pond(0f, 0f, 2f, new() { SwellAmplitude = .3f, SwellWavelength = 5f, SwellDirectionDegrees = 110f, SwellComponents = 11,
            RippleComponents = 0, WaveWarpStrength = .7f })) with
            { Scene = water => (water.ClipmapBandLimitSamples, water.FootprintSamples) = (.2f, 3f), Time = 12.25f };
        // The nearest rectangle holds the surface, whose centre is not the nearest.
        View slanted = new(new(0f, 10f, 0f), Vector3.Normalize(new Vector3(0f, -1f, -1f)), down.Projection);
        yield return new(slanted, [new(100f, 5f, 0f, 100f), new(1f, 0f, 0f, .5f), Pond(0f, 9f, 1f, dry)], -Vector3.UnitY);
        // Without an inverse the eye is the near edge, and it puts the corner of the window on a negative zero.
        yield return new(new(new(59.95f, 10f, 0f), Vector3.Normalize(new Vector3(-1f, -.01f, 0f)), Perspective(1f, .1f, 100f) with { M22 = 0f }),
            [Between(32f, 32f, 34f, 34f), Between(20f, 32f, 32f, 34f)], -Vector3.UnitY);

        Frame Down(params WaterPlane[] planes) => new(down, planes, -Vector3.UnitY);

        static WaterPlane Pond(float x, float y, float half, WaterLook? look = null) => new(x, y, 0f, half, look: look);

        static WaterPlane Between(float lowX, float lowZ, float highX, float highZ) =>
            new((lowX + highX) * .5f - 32f, 0f, (lowZ + highZ) * .5f - 32f, (highX - lowX) * .5f, (highZ - lowZ) * .5f);
    }

    static IEnumerable<Frame> Sweep()
    {
        var random = new Random(20261225);
        WaterLook?[] looks =
        [
            null, new(), new(), new() { CausticStrength = .5f, RippleSeed = 2f, WaveSpeed = .3f }, new() { CausticStrength = 4f, Clarity = 9f },
            new() { UnderwaterCaustics = false }, new() { CausticStrength = 0f }, new() { WaterColumnLight = true, Clarity = 2f, WaterColor = new Color(.2f, .4f, .1f) },
            new() { AbsorptionPerMetre = new Color(.05f, .3f, .7f), SwellWavelength = 7f, SwellSpeed = .4f, SwellSteepness = .2f },
        ];
        float[] levels = [-3f, 0f, .4f, 5f];
        for (int i = 0; i < 600; i++)
        {
            var (forward, up) = (i % 8) switch
            {
                0 => (Vector3.Normalize(new Vector3(Between(random, -1f, 1f), 0f, Between(random, -1f, 1f))), Vector3.UnitY),
                1 => (-Vector3.UnitY, Vector3.UnitZ),
                2 => (Vector3.Normalize(new Vector3(Between(random, -.5f, .5f), 1f, Between(random, -.5f, .5f))), Vector3.UnitZ),
                _ => (Vector3.Normalize(new Vector3(Between(random, -1f, 1f), Between(random, -1.2f, .2f), Between(random, -1f, 1f))), Vector3.UnitY),
            };
            var eye = new Vector3(Between(random, -90f, 90f), random.Next(6) == 0 ? Between(random, -8f, 4f) : Between(random, 5.5f, 70f), Between(random, -90f, 90f));
            var projection = random.Next(4) == 0 ? Matrix4x4.CreateOrthographic(40f, 22f, -5f, 200f)
                : Perspective(Between(random, .2f, 1.7f), .1f, 400f) with { M31 = Between(random, -.2f, .2f), M32 = Between(random, -.2f, .2f) };
            if (i % 37 == 0) projection.M11 = 0f;
            var origin = random.Next(4) switch
            {
                0 => FarOut, 1 => new Vector3(Between(random, -4000f, 4000f), random.Next(-3, 3), Between(random, -4000f, 4000f)), _ => Vector3.Zero,
            };
            // Most bodies stand around the ground the camera looks at, where the window lies.
            float reach = forward.Y < -.05f ? MathF.Min(eye.Y / -forward.Y, 60f) : 25f;
            var ground = eye + forward * reach;
            var planes = new WaterPlane[random.Next(1, 14)];
            for (int body = 0; body < planes.Length; body++)
            {
                float half = random.Next(15) == 0 ? 50000f : MathF.Pow(10f, Between(random, -.7f, 1.7f)), narrow = half * Between(random, .1f, 1f);
                float x = ground.X + Between(random, -40f, 40f), z = ground.Z + Between(random, -40f, 40f);
                // Half of them stand on the lattice, so their edges meet.
                if (random.Next(2) == 0) (x, z, half, narrow) = (Snapped(x), Snapped(z), Snapped(half) + .5f, Snapped(narrow) + .5f);
                planes[body] = new(x, levels[random.Next(levels.Length)], z, half, narrow, look: looks[random.Next(looks.Length)]);
            }
            var sun = Sun(random.Next(20) == 0 ? -3f : Between(random, .5f, 89f), Between(random, 0f, 360f)) * Between(random, .5f, 3f);
            yield return new(new(eye, forward, projection, origin, up), planes, sun, Time: Between(random, 0f, 500f));
        }

        static float Snapped(float value) => MathF.Round(value * 2f) * .5f;
    }

    static Vector3 Sun(float elevation, float azimuth)
    {
        var (sine, cosine) = MathF.SinCos(elevation * MathF.PI / 180f);
        var (z, x) = MathF.SinCos(azimuth * MathF.PI / 180f);
        return new(cosine * x, -sine, cosine * z);
    }

    /// <summary>The managed plan and the bytes its renderer uploads for it, on a device that draws nothing.</summary>
    sealed class ManagedPlan : IDisposable
    {
        readonly FakeGpuDevice _device;
        readonly GpuRetireQueue _retired;
        readonly WaterCausticPlan _plan = new();
        readonly WaterSettings _scratch = new();
        readonly RecordingGpuCommandList _commands = new(new NullGpuCommandList()) { CapturePayloads = true };

        internal ManagedPlan(GpuCapabilities capabilities)
        {
            _device = new FakeGpuDevice(capabilityOverride: capabilities);
            _retired = GpuRetireQueue.Create(_device);
        }

        internal (WaterCausticDiagnostics Counts, byte[] Slots, byte[] Instances) Build(Scene3D scene, View view, Frame frame)
        {
            var planes = scene.RelativeWaterPlanes();
            var (water, latched) = (scene.Post.Water, scene.CurrentFrameView);
            _plan.Build(planes, water, frame.Sun, view.Eye + view.Origin - view.Origin, view.Forward, latched.ViewProjection,
                ClusterFrameGrid.IsOrthographic(latched.Projection), view.Origin);
            if (!_plan.Active) return (_plan.Diagnostics, [], []);
            // No view of the scene records, so each one starts from atlases of its own size.
            using var renderer = new WaterCausticRenderer(_device, _retired);
            renderer.EnsureLayers(WaterCausticPlan.RequiredLayers(planes, water, _scratch));
            _commands.Clear();
            renderer.Record(_commands, _plan, planes, water, frame.Sun, frame.Time, view.Origin);
            Assert.Equal(2, _commands.Uploads.Count);
            int used = _plan.Bodies.Length * (int)WaterCausticRenderer.SlotBytes;
            return (_plan.Diagnostics, _commands.Uploads[0].Data![..used], _commands.Uploads[1].Data!);
        }

        public void Dispose()
        {
            _commands.Dispose();
            _retired.Dispose();
            _device.Dispose();
        }
    }
}
