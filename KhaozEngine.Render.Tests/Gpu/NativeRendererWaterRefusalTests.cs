using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_water_parts;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterRefusalTests
{
    const int Width = 64, Height = 48;

    [NativeRendererCandidateTheory]
    [InlineData("ocean")]
    [InlineData("volume")]
    [InlineData("column")]
    [InlineData("deep column")]
    [InlineData("caustics")]
    [InlineData("bounded")]
    public void EachPartThatIsNotDrawnRefusesItsFirstRecord(string part)
    {
        Action<Scene3D> draw = _ => { };
        NativeRendererRosterTests.VerifyRefusal(Width, Height, (scene, _) => draw = Queue(scene, part),
            (scene, _) => draw(scene), shadows: null, NativeRendererFeature.Water,
            scene => Assert.Equal(CarriedParts(part), WaterParts(scene.LastNativeFramePacket)));
    }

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
    [InlineData(RendererKind.Managed)]
    [InlineData(RendererKind.Native)]
    public void AnInvalidLookIsRefusedAtThePreparationAndTheNextFrameRecords(RendererKind renderer)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: renderer);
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
    [InlineData(RendererKind.Managed)]
    [InlineData(RendererKind.Native)]
    public void AnOpticsFieldThatIsGoneIsRefusedAndTheNextFrameRecords(RendererKind renderer)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: renderer);
        using var other = new Scene3D(device, target.Outputs, renderer: renderer);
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
            uint? without = renderer == RendererKind.Native && gone == "before the record"
                ? LibraryDraws(device, scene, target) : null;
            var live = scene.LoadWaterOpticsField(bed);
            scene.Begin();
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

        void Draw(WaterOpticsHandle field) => scene.DrawWater(new WaterPlane(0f, 0f, 0f, 4f,
            optics: new WaterOpticsBinding(field, new Vector3(-4f, 0f, -4f), new Vector2(8f))));

        static void Refused(Action use) => Assert.Throws<ArgumentException>(use);
    }

    /// <summary>Records the prepared view without the checks of the scene and returns how many draws it holds.</summary>
    static unsafe uint LibraryDraws(IGpuDevice device, Scene3D scene, IGpuFramebuffer target)
    {
        khaoz_render_record_results results;
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(NativeRendererWaterRefusalTests)))
        {
            khaoz_render_refusal refusal;
            Assert.Equal((int)khaoz_status_code.KHAOZ_OK, KhaozNative.khaoz_render_record(scene.NativeRendererTokenForTests,
                ((INativeGpuToken)commands).NativeToken, ((INativeGpuToken)target).NativeToken, &results, &refusal));
            (commands as IGpuCommandListNativeRecording)?.AfterNativeRecording();
        }
        device.Submit(commands);
        device.WaitForIdle();
        return results.recorded_draw_count;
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

    static Action<Scene3D> Queue(Scene3D scene, string part)
    {
        var water = scene.Post.Water;
        switch (part)
        {
            case "ocean": water.WaveSource = WaterWaveSource.FftOcean; break;
            case "volume": water.UnderwaterSunlight = true; break;
            case "column": water.WaterColumnLight = true; break;
            case "deep column":
                water.WaterColumnLight = true;
                return target =>
                {
                    target.DrawWater(new WaterPlane(0f, 0f, 0f, 4f, floorY: 0f));
                    target.DrawWater(new WaterPlane(0f, 0f, 0f, 4f, floorY: -1f));
                };
            case "caustics": water.UnderwaterCaustics = true; break;
            case "bounded":
                byte[] domain = WaterSurfaceDomain.Encode([Vector2.Zero, Vector2.UnitX, Vector2.UnitY]);
                var mesh = scene.LoadWaterMesh(MeshPrimitives.Plane(2, 2), domain);
                return target => target.DrawWater(new WaterSurfaceMesh(mesh, default, Matrix4x4.Identity, new WaterLook()));
        }
        return target => target.DrawWater(new WaterPlane(0f, 0f, 0f, 4f));
    }

    static khaoz_render_water_parts CarriedParts(string part) => part switch
    {
        "ocean" => KHAOZ_RENDER_WATER_PLANES | KHAOZ_RENDER_WATER_OCEAN,
        "volume" => KHAOZ_RENDER_WATER_PLANES | KHAOZ_RENDER_WATER_VOLUMES,
        "column" or "deep column" => KHAOZ_RENDER_WATER_PLANES | KHAOZ_RENDER_WATER_COLUMN_LIGHT | KHAOZ_RENDER_WATER_VOLUMES,
        "caustics" => KHAOZ_RENDER_WATER_PLANES | KHAOZ_RENDER_WATER_CAUSTICS | KHAOZ_RENDER_WATER_VOLUMES,
        "bounded" => KHAOZ_RENDER_WATER_BOUNDED,
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, null),
    };

    static khaoz_render_water_parts WaterParts(ReadOnlySpan<byte> packet)
    {
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        int stride = Unsafe.SizeOf<khaoz_render_packet_block>();
        for (int i = 0; i < header.block_count; i++)
        {
            var block = MemoryMarshal.Read<khaoz_render_packet_block>(packet[((int)header.header_size + i * stride)..]);
            if (block.kind == (uint)khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_WATER_SETTINGS)
                return (khaoz_render_water_parts)MemoryMarshal.Read<khaoz_render_water_settings>(packet[(int)block.offset..]).parts;
        }
        return 0;
    }
}
