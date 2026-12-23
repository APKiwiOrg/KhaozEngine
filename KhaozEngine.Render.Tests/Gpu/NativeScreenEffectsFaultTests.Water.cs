using System;
using System.Numerics;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData(WaterGridMode.CameraFocused, DelayImageFailure, 3)]
    [InlineData(WaterGridMode.CameraFocused, DelayBufferFailure, 5)]
    [InlineData(WaterGridMode.CameraFocused, DelayDescriptorFailure, 1)]
    [InlineData(WaterGridMode.CameraFocused, DelayPipelineFailure, 1)]
    [InlineData(WaterGridMode.Clipmap, DelayBufferFailure, 5)]
    [InlineData(WaterGridMode.Clipmap, DelayDescriptorFailure, 2)]
    [InlineData(WaterGridMode.Clipmap, DelayPipelineFailure, 2)]
    public void ARefusedWaterResourceIsReleasedAndTheRetryDraws(WaterGridMode grid, byte fault, int resources)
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
            var ponds = Ponds(rig.Scene, grid);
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
    [InlineData(WaterGridMode.CameraFocused, 1)]
    [InlineData(WaterGridMode.CameraFocused, 2)]
    [InlineData(WaterGridMode.CameraFocused, 3)]
    [InlineData(WaterGridMode.Clipmap, 1)]
    [InlineData(WaterGridMode.Clipmap, 2)]
    [InlineData(WaterGridMode.Clipmap, 3)]
    [InlineData(WaterGridMode.Clipmap, 4)]
    public void RefusedWaterGrowthKeepsTheRecordedPlanes(WaterGridMode grid, int creation)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48);
        bool rings = grid == WaterGridMode.Clipmap;
        var ponds = Ponds(rig.Scene, grid);
        rig.Record(_ => ponds(1));
        var recorded = rig.Pixels();
        Assert.Equal(rings ? 1 : 0, rig.Scene.LastWaterStats.ClipmapRebuilds);

        rig.Scene.Begin();
        ponds(6);
        Assert.False(rig.TryRecordView(DelayBufferFailure, creation));
        Assert.Equal(rings ? 1 : 0, rig.Scene.LastWaterStats.ClipmapRebuilds);
        rig.Record(_ => ponds(1));
        Assert.Equal(recorded, rig.Pixels());
        Assert.Equal(0, rig.Scene.LastWaterStats.ClipmapRebuilds);
        rig.Record(_ => ponds(6));
        Assert.NotEqual(recorded, rig.Pixels());
        Assert.Equal(rings ? 6 : 0, rig.Scene.LastWaterStats.ClipmapRebuilds);
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(WaterGridMode.CameraFocused, "gone")]
    [InlineData(WaterGridMode.CameraFocused, "culled")]
    [InlineData(WaterGridMode.CameraFocused, "gone after a refused record")]
    [InlineData(WaterGridMode.Clipmap, "gone")]
    public void AReplacedShadowAtlasLeavesWithTheWaterSetThatNamedIt(WaterGridMode grid, string water)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48, shadows: new()
            { Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 1 });
        var scene = rig.Scene;
        var ponds = Ponds(scene, grid);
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

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void AReplacedSlotBufferLeavesWithTheSetOfTheProgramThatSitsOut(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        var ponds = Ponds(rig.Scene, WaterGridMode.Clipmap);
        rig.Record(_ => ponds(1));
        var both = rig.Live();

        var at = rig.Scene.Camera.Target;
        rig.Record(scene =>
        {
            for (int i = 0; i < 3; i++) scene.DrawWater(new WaterPlane(at.X - i, at.Y, at.Z, 1f));
        });
        Assert.Equal(both with { DescriptorSets = both.DescriptorSets - 1 }, rig.Live());
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void ASubmittedRefusalCostsTheClipmapGridsItWrote(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var other = NativeRendererParityTests.OpenCandidate();
        using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(extent));
        using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
        using var rig = new Rig(gpu, extent);
        var ponds = Ponds(rig.Scene, WaterGridMode.Clipmap);
        rig.Record(_ => ponds(1));
        var recorded = rig.Pixels();

        // The host target is refused in the last passes, after the first slice holds the grid of another plane.
        rig.Scene.Begin();
        var at = rig.Scene.Camera.Target;
        rig.Scene.DrawWater(new WaterPlane(at.X + 1f, at.Y, at.Z, 1f));
        Assert.False(rig.TryRecordView(fault: null, host: foreignTarget, submitRefused: true));

        rig.Record(_ => ponds(1));
        Assert.Equal(recorded, rig.Pixels());
        Assert.Equal(1, rig.Scene.LastWaterStats.ClipmapRebuilds);
        rig.Close();
    }

    static Action<int> Ponds(Scene3D scene, WaterGridMode grid)
    {
        scene.Post.Water.GridMode = grid;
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
