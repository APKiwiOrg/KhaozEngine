using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // No framebuffer reaches the device. The third buffer carries the patches up, and the fourth set is the lit one that names the map.
    [NativeRendererFaultTheory]
    [InlineData(false, DelayImageFailure, 2)]
    [InlineData(false, DelayBufferFailure, 3)]
    [InlineData(false, DelayDescriptorFailure, 4)]
    [InlineData(false, DelayPipelineFailure, 3)]
    [InlineData(true, DelayImageFailure, 2)]
    [InlineData(true, DelayBufferFailure, 3)]
    [InlineData(true, DelayDescriptorFailure, 4)]
    public void ARefusedCausticGrowthKeepsTheRecordedAtlasesAndTheRetryDraws(bool later, byte fault, int creations)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var idle = new Rig(gpu, 48);
        var expected = Draw(refused: 0);
        Assert.NotEqual(expected.Before, expected.After);
        for (int i = 1; i <= creations; i++)
        {
            var live = idle.Live();
            var retried = Draw(i);
            Assert.Equal(expected.Before, retried.Before);
            Assert.Equal(expected.After, retried.After);
            Assert.Equal(live, idle.Live());
        }
        idle.Close();

        (byte[] Before, byte[] After) Draw(int refused)
        {
            using var rig = new Rig(gpu, 48);
            rig.ResetsUploadPool = true;
            var scene = rig.Scene;
            var ponds = Bands(scene);
            for (int i = 0; i < 3; i++) Recorded();
            var (pixels, counts, atlases, images) = (rig.Pixels(), scene.WaterCausticDiagnostics, Atlases(scene), rig.Live().Images);
            Assert.Equal(later ? 1 : 0, counts.Layers);
            Assert.Equal(later, atlases.Length != 0);
            if (refused == 0) Assert.Equal(creations, rig.Created(fault, () => rig.Record(_ => ponds(6))));
            else
            {
                scene.Begin();
                ponds(6);
                // An atlas from 1 MiB asks for own memory first and for a shared block after a refusal.
                bool asksTwice = fault == DelayImageFailure;
                if (asksTwice) rig.Control(FailNextTwoImageCreations);
                Assert.False(rig.TryRecordView(fault, asksTwice ? refused - 1 : refused));
                Assert.Equal(counts, scene.WaterCausticDiagnostics);
                Assert.Equal(atlases, Atlases(scene));
                Recorded();
                Assert.Equal(pixels, rig.Pixels());
                Assert.Equal(images, rig.Live().Images);
                rig.Record(_ => ponds(6));
            }
            Assert.Equal(new(6, 6, 0, 0, 4), scene.WaterCausticDiagnostics);
            // The replaced atlases leave with the record.
            Assert.Equal(images + (later ? 0u : 2u), rig.Live().Images);
            var after = rig.Pixels();
            rig.Close();
            return (pixels, after);

            void Recorded() => rig.Record(_ => ponds(later ? 1 : 0));
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void AReplacedCausticAtlasLeavesWithAViewThatDrawsNone(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        var ponds = Bands(rig.Scene);
        rig.Record(_ => ponds(1));
        uint images = rig.Live().Images;

        // The sun stands below the horizon, so the larger atlases replace the smaller ones without a draw.
        rig.Scene.Post.LightDirection = Vector3.UnitY;
        rig.Record(_ => ponds(6));
        Assert.Equal(new(6, 0, 0, 0, 0), rig.Scene.WaterCausticDiagnostics);
        Assert.Equal(images, rig.Live().Images);
        rig.Close();
    }

    // The host target is refused in the last passes, when both atlases have been drawn and the lit sets name the map.
    [NativeRendererFaultTheory]
    [InlineData(1)]
    [InlineData(6)]
    public void ASubmittedRefusalLeavesNoCausticAtlasThatNoRecordDrew(int bodies)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var other = NativeRendererParityTests.OpenCandidate();
        using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(48));
        using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
        using var rig = new Rig(gpu, 48);
        var scene = rig.Scene;
        var ponds = Bands(scene);
        for (int i = 0; i < 2; i++) rig.Record(_ => ponds(1));
        var (pixels, atlases, images) = (rig.Pixels(), Atlases(scene), rig.Live().Images);
        Assert.NotEmpty(atlases);

        scene.Begin();
        ponds(bodies);
        Assert.False(rig.TryRecordView(fault: null, host: foreignTarget, submitRefused: true));
        Assert.Equal(images, rig.Live().Images);
        Assert.Equal(bodies == 1 ? [] : atlases, Atlases(scene));

        rig.Record(_ => ponds(1));
        Assert.Equal(pixels, rig.Pixels());
        Assert.Equal(atlases, Atlases(scene));
        rig.Close();
    }

    static byte[] Atlases(Scene3D scene)
    {
        return [.. Recording(KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_FIELD), .. Recording(KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_MAP)];

        byte[] Recording(khaoz_render_diagnostic_kind kind)
        {
            var bytes = new byte[scene.CopyNativeRecordedDiagnostics((uint)kind, [])];
            if (bytes.Length != 0) Assert.Equal(bytes.Length, scene.CopyNativeRecordedDiagnostics((uint)kind, bytes));
            return bytes;
        }
    }

    /// <summary>Six bodies that dim the floor, of which the first ones throw bands. All six need every growth at once.</summary>
    static Action<int> Bands(Scene3D scene)
    {
        var water = scene.Post.Water;
        (water.SwellAmplitude, water.AbsorptionPerMetre, water.UnderwaterSunlight) = (0f, new Color(.9f, .4f, .2f), true);
        var floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
        var at = scene.Camera.Target;
        WaterLook dark = new(), bright = new() { UnderwaterCaustics = true }, strong = new() { UnderwaterCaustics = true, CausticStrength = 3f, RippleSeed = 2f };
        return bodies =>
        {
            scene.EffectTimeSeconds = .5f;
            scene.Draw(floor, Matrix4x4.CreateTranslation(at - Vector3.UnitY), new Color(.7f, .5f, .3f));
            for (int i = 0; i < 6; i++)
            {
                var look = i >= bodies ? dark : i % 2 == 0 ? bright : strong;
                scene.DrawWater(new WaterPlane(at.X - 3f + i, at.Y + i * .01f, at.Z, i < 4 ? .5f : 30f, look: look, floorY: at.Y - 2f));
            }
        };
    }
}
