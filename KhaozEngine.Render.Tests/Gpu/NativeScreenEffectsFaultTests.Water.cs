using System;
using System.Numerics;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    private const byte DelayBufferFailure = 114;

    [NativeRendererFaultTheory]
    [InlineData(DelayImageFailure, 3)]
    [InlineData(DelayBufferFailure, 5)]
    [InlineData(DelayDescriptorFailure, 1)]
    [InlineData(DelayPipelineFailure, 1)]
    public void ARefusedWaterResourceIsReleasedAndTheRetryDraws(byte fault, int resources)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var idle = new Rig(gpu, 48);
        var expected = Draw(refused: 0);
        Assert.NotEqual(expected.Dry, expected.Wet);
        for (int i = 1; i <= resources; i++)
        {
            var before = idle.Live();
            var retried = Draw(i);
            Assert.Equal(expected.Dry, retried.Dry);
            Assert.Equal(expected.Wet, retried.Wet);
            Assert.Equal(before, idle.Live());
        }
        idle.Close();

        (byte[] Dry, byte[] Wet) Draw(int refused)
        {
            using var rig = new Rig(gpu, 48);
            var ponds = Ponds(rig.Scene);
            rig.Record(_ => ponds(0));
            var dry = rig.Pixels();
            if (refused == 0) Assert.Equal(resources, rig.Created(fault, () => rig.Record(_ => ponds(1))));
            else
            {
                rig.Scene.Begin();
                ponds(1);
                Assert.False(rig.TryRecordView(fault, refused));
                rig.Record(_ => ponds(1));
            }
            var wet = rig.Pixels();
            rig.Close();
            return (dry, wet);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RefusedWaterGrowthKeepsTheRecordedPlanes(int creation)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48);
        var ponds = Ponds(rig.Scene);
        rig.Record(_ => ponds(1));
        var recorded = rig.Pixels();

        rig.Scene.Begin();
        ponds(6);
        Assert.False(rig.TryRecordView(DelayBufferFailure, creation));
        rig.Record(_ => ponds(1));
        Assert.Equal(recorded, rig.Pixels());
        rig.Record(_ => ponds(6));
        Assert.NotEqual(recorded, rig.Pixels());
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData("gone")]
    [InlineData("culled")]
    [InlineData("gone after a refused record")]
    public void AReplacedShadowAtlasLeavesWithTheWaterSetThatNamedIt(string water)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48, shadows: new()
            { Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 1 });
        var scene = rig.Scene;
        var ponds = Ponds(scene);
        rig.Record(_ => ponds(1));
        uint images = rig.Live().Images;

        scene.RequestShadowMapLayout(512, 1);
        if (water == "gone after a refused record")
        {
            // A target of another device refuses at the final blit, after every pass is prepared.
            using var other = NativeRendererParityTests.OpenCandidate();
            using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(48));
            using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
            uint foreign = rig.Live().Images - images;
            rig.RecordRefused(draw: _ => ponds(0), host: foreignTarget);
            Assert.Equal(images + foreign + 1, rig.Live().Images);
        }
        rig.Record(_ =>
        {
            ponds(0);
            if (water == "culled") scene.DrawWater(new WaterPlane(scene.Camera.Target.X + 500f, 0f, 0f, 1f));
        });
        Assert.Equal(images, rig.Live().Images);
        rig.Record(_ => ponds(1));
        Assert.Equal(images, rig.Live().Images);
        rig.Close();
    }

    static Action<int> Ponds(Scene3D scene)
    {
        var floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
        var still = new WaterLook { SwellAmplitude = 0f };
        var at = scene.Camera.Target;
        return pairs =>
        {
            scene.EffectTimeSeconds = .5f;
            scene.Draw(floor, Matrix4x4.CreateTranslation(at - 2f * Vector3.UnitY));
            for (int i = 0; i < pairs; i++)
            {
                scene.DrawWater(new WaterPlane(at.X - 1f + i * .3f, at.Y + i * .1f, at.Z, 1.5f));
                scene.DrawWater(new WaterPlane(at.X + 1f - i * .3f, at.Y + .05f + i * .1f, at.Z, 1f, look: still));
            }
        };
    }
}
