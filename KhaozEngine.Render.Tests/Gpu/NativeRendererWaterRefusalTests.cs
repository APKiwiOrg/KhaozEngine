using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterRefusalTests
{
    const int Width = 64, Height = 48;

    [NativeRendererCandidateTheory]
    [InlineData("plane")]
    [InlineData("bounded")]
    public void WaterQueuedAfterThePreparationIsRefusedAndTheFrameStillRecords(string surface)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        var draw = Queue(scene, surface);
        scene.Begin();
        scene.PrepareFrame(Width, Height);

        Assert.Throws<InvalidOperationException>(() => draw(scene));

        using (GpuRecording.Open(device, commands, nameof(NativeRendererWaterRefusalTests)))
            Assert.True(scene.TryRecordNativeFrame(commands, Width, Height, target, out _));
        device.Submit(commands);
        device.WaitForIdle();
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void AnInvalidLookIsRefusedAtThePreparationAndTheNextFrameRecords(RendererArm renderer)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: (RendererKind)renderer);
        var look = new WaterLook { CausticStrength = float.NaN, Clarity = 0f };
        foreach (string setting in (string[])[nameof(WaterSettings.CausticStrength), nameof(WaterSettings.Clarity)])
        {
            scene.Begin();
            scene.DrawWater(new WaterPlane(0f, 0f, 0f, 4f, look: look));
            look.UnderwaterCaustics = setting == nameof(WaterSettings.CausticStrength);
            look.WaterColumnLight = setting == nameof(WaterSettings.Clarity);
            Assert.Equal(setting, Assert.Throws<ArgumentException>(() => scene.PrepareFrame(Width, Height)).ParamName);

            look.UnderwaterCaustics = look.WaterColumnLight = false;
            Record(device, scene, target);
        }

        // Managed finds this one only while it draws the clipmap.
        var water = scene.Post.Water;
        (water.GridMode, water.SwellAmplitude, water.SwellWavelength) = (WaterGridMode.Clipmap, .05f, 3f);
        foreach (var kept in (WaterLook?[])[null, look])
        {
            scene.Begin();
            scene.DrawWater(new WaterPlane(0f, 0f, 0f, 4f));
            scene.DrawWater(new WaterPlane(0f, 0f, 0f, 4f, look: look));
            scene.DrawWater(new WaterPlane(0f, 0f, 0f, -4f));
            Assert.Throws<ArgumentException>(() => Record(device, scene, target));
            // The refused frame has numbered both looks, and a frame that draws forgets them.
            scene.Begin();
            scene.DrawWater(new WaterPlane(0f, 0f, 0f, 4f, look: kept));
            Record(device, scene, target);
        }
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void AnOpticsFieldThatIsGoneIsRefusedAndTheNextFrameRecords(RendererArm renderer)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: (RendererKind)renderer);
        using var other = new Scene3D(device, target.Outputs, renderer: (RendererKind)renderer);
        var bed = new WaterOpticsField(2, 2, [2f, 1f, 2f, 1f]);
        scene.Post.Water.SwellAmplitude = 0f;
        scene.UnloadWaterOpticsField(default);
        var foreign = other.LoadWaterOpticsField(bed);
        Refused(() => scene.UnloadWaterOpticsField(foreign));
        Refused(() => Draw(foreign));

        foreach (string gone in (string[])["before the draw", "before the preparation", "before the record"])
        {
            var field = scene.LoadWaterOpticsField(bed);
            scene.Begin();
            if (gone != "before the draw") Draw(field);
            if (gone == "before the record") scene.PrepareFrame(Width, Height);
            scene.UnloadWaterOpticsField(field);
            Refused(() => scene.UnloadWaterOpticsField(field));
            Refused(gone switch
            {
                "before the draw" => () => Draw(field),
                "before the preparation" => () => scene.PrepareFrame(Width, Height),
                _ => () => Record(device, scene, target),
            });
            // A producer without that check gets the frame without the plane.
            uint? without = renderer == RendererArm.Native && gone == "before the record"
                ? LibraryDraws(device, scene, target) : null;
            var live = scene.LoadWaterOpticsField(bed);
            scene.Begin();
            // An ocean bounds its waves nowhere, so no field is known to cover it.
            Assert.Throws<NotSupportedException>(() => Draw(live, new WaterLook { WaveSource = WaterWaveSource.FftOcean }));
            Draw(live);
            if (without is { } draws)
            {
                scene.PrepareFrame(Width, Height);
                Assert.Equal(draws + 1, LibraryDraws(device, scene, target));
            }
            Record(device, scene, target);
            scene.UnloadWaterOpticsField(live);
        }
        Assert.Equal((0, 0L, 6), (scene.WaterOpticsStats.LiveFields, scene.WaterOpticsStats.LiveTextureBytes, scene.WaterOpticsStats.UploadCount));
        CheckValidation(device);

        var last = scene.LoadWaterOpticsField(bed);
        scene.Dispose();
        scene.UnloadWaterOpticsField(last);
        Assert.Throws<ObjectDisposedException>(() => scene.LoadWaterOpticsField(bed));

        void Draw(WaterOpticsHandle field, WaterLook? look = null) => scene.DrawWater(new WaterPlane(0f, 0f, 0f, 4f, look: look,
            optics: new WaterOpticsBinding(field, new Vector3(-4f, 0f, -4f), new Vector2(8f))));

        static void Refused(Action use) => Assert.Throws<ArgumentException>(use);
    }

    [NativeRendererCandidateTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void ASurfaceWhoseMeshIsGoneIsRefusedAndTheNextFrameRecords(RendererArm renderer)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: (RendererKind)renderer);
        var still = new WaterLook { SwellAmplitude = 0f };
        var floor = BoundedWaterMeshes.Floor(scene);
        MeshHandle kept = Pond(scene), mesh = Pond(scene);
        byte[] both = Frame(mesh), alone = Frame();
        Assert.NotEqual(alone, both);
        foreach (string gone in (string[])["before the draw", "before the preparation", "before the record"])
        {
            Queue(gone == "before the draw" ? [] : [mesh]);
            if (gone == "before the record") scene.PrepareFrame(Width, Height);
            scene.UnloadMesh(mesh);
            if (gone == "before the draw") Assert.Throws<ArgumentException>(() => Draw(mesh, -1f));
            // A native frame that is prepared draws without the surface, and the one behind it keeps its place.
            if (gone == "before the draw" || (renderer == RendererArm.Native && gone == "before the record"))
            {
                Record(device, scene, target);
                Assert.Equal(alone, Pixels());
            }
            else Assert.Throws<InvalidOperationException>(() => Record(device, scene, target));
            mesh = Pond(scene);
            Assert.Equal(both, Frame(mesh));
        }
        CheckValidation(device);

        byte[] Frame(params MeshHandle[] others)
        {
            Queue(others);
            Record(device, scene, target);
            return Pixels();
        }

        void Queue(params MeshHandle[] others)
        {
            scene.Begin();
            floor(scene.Camera.Target - Vector3.UnitY);
            foreach (var other in others) Draw(other, -1f);
            Draw(kept, 1f);
        }

        void Draw(MeshHandle surface, float x) =>
            scene.DrawWater(new WaterSurfaceMesh(surface, default, Matrix4x4.CreateTranslation(scene.Camera.Target + new Vector3(x, 0f, 0f)), still));

        byte[] Pixels() => GpuReadback.ToRgba(device, texture, Width, Height);
    }

    [NativeRendererCandidateTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void ADomainGoesToOneFlatLiveMeshOnce(RendererArm renderer)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: (RendererKind)renderer);
        byte[] domain = WaterSurfaceDomain.Encode(Corner);
        MeshHandle flat = scene.LoadMesh(MeshPrimitives.Plane(2, 2)), box = scene.LoadMesh(MeshPrimitives.Box()), gone = scene.LoadMesh(MeshPrimitives.Plane(2, 2));
        scene.UnloadMesh(gone);
        Assert.Throws<ArgumentException>(() => scene.LoadWaterDomain(gone, domain));
        Assert.Throws<ArgumentException>(() => scene.LoadWaterDomain(box, domain));
        Assert.Throws<ArgumentException>(() => scene.LoadWaterDomain(flat, domain.AsMemory(16)));
        scene.Begin();
        foreach (var mesh in (MeshHandle[])[flat, box])
            Assert.Throws<ArgumentException>(() => Draw(mesh));

        scene.LoadWaterDomain(flat, domain);
        Assert.Throws<InvalidOperationException>(() => scene.LoadWaterDomain(flat, domain));
        Draw(flat);
        Record(device, scene, target);
        CheckValidation(device);

        void Draw(MeshHandle mesh) => scene.DrawWater(new WaterSurfaceMesh(mesh, default, Matrix4x4.Identity, new WaterLook()));
    }

    static uint LibraryDraws(IGpuDevice device, Scene3D scene, IGpuFramebuffer target) =>
        LibraryResults(device, scene, target).recorded_draw_count;

    /// <summary>Records the prepared view without the checks of the scene and returns what the library counted.</summary>
    internal static unsafe khaoz_render_record_results LibraryResults(IGpuDevice device, Scene3D scene, IGpuFramebuffer target)
    {
        khaoz_render_record_results results;
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(NativeRendererWaterRefusalTests)))
        {
            khaoz_render_refusal refusal;
            Assert.Equal((int)khaoz_status_code.KHAOZ_OK, KhaozNative.khaoz_render_record(scene.NativeRendererTokenForTests,
                ((INativeGpuToken)commands).NativeToken, ((INativeGpuToken)target).NativeToken, 0, &results, &refusal));
            (commands as IGpuCommandListNativeRecording)?.AfterNativeRecording();
        }
        device.Submit(commands);
        device.WaitForIdle();
        return results;
    }

    static void Record(IGpuDevice device, Scene3D scene, IGpuFramebuffer target)
    {
        scene.PrepareFrame(Width, Height);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(NativeRendererWaterRefusalTests)))
            scene.RenderInternal(commands, Width, Height, target);
        device.Submit(commands);
        device.WaitForIdle();
    }

    static Action<Scene3D> Queue(Scene3D scene, string surface)
    {
        if (surface == "plane") return target => target.DrawWater(new WaterPlane(0f, 0f, 0f, 4f));
        var mesh = Pond(scene);
        return target => target.DrawWater(new WaterSurfaceMesh(mesh, default, Matrix4x4.Identity, new WaterLook()));
    }

    static readonly Vector2[] Corner = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY];

    static MeshHandle Pond(Scene3D scene) => BoundedWaterMeshes.Load(scene, MeshPrimitives.Plane(2, 2), Corner);
}
