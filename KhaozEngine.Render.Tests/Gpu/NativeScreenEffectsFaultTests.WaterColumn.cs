using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData("first water", DelayImageFailure)]
    [InlineData("first water", DelayBufferFailure)]
    [InlineData("first water", DelayDescriptorFailure)]
    [InlineData("first water", DelayPipelineFailure)]
    [InlineData("opted in", DelayImageFailure)]
    [InlineData("opted in", DelayDescriptorFailure)]
    [InlineData("replaced targets", DelayImageFailure)]
    [InlineData("replaced targets", DelayDescriptorFailure)]
    [InlineData("replaced targets", DelayPipelineFailure)]
    public void ARefusedColumnResourceLeavesTheRecordedFrameAndTheRetryDraws(string change, byte fault)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var idle = new Rig(gpu, 48);
        int creations = 0;
        var expected = Draw(refused: 0);
        Assert.NotEqual(expected.Before, expected.After);
        Assert.NotEqual(0, creations);
        if (change == "opted in") Assert.Equal(fault == DelayImageFailure ? 1 : 2, creations);
        for (int i = 1; i <= creations; i++)
        {
            var before = idle.Live();
            var retried = Draw(i);
            Assert.Equal(expected.Before, retried.Before);
            Assert.Equal(expected.After, retried.After);
            Assert.Equal(before, idle.Live());
        }
        idle.Close();

        (byte[] Before, byte[] After) Draw(int refused)
        {
            using var rig = new Rig(gpu, 48);
            rig.ResetsUploadPool = true;
            var pools = Pools(rig.Scene);
            Recorded();
            var recorded = rig.Pixels();
            if (refused != 0)
            {
                var live = rig.Live();
                rig.Scene.Begin();
                Changed();
                Assert.False(rig.TryRecordView(fault, refused));
                rig.Scene.Post.Hdr.Enabled = false;
                Assert.Equal(0, rig.Created(fault, Recorded));
                Assert.Equal(recorded, rig.Pixels());
                // The textures the water binds for its unused parts stay with the renderer once they exist.
                if (change != "first water") Assert.Equal(live.Images, rig.Live().Images);
            }
            int made = rig.Created(fault, () => rig.Record(_ => Changed()));
            if (refused == 0) creations = made;
            var pixels = rig.Pixels();
            rig.Close();
            return (recorded, pixels);

            void Recorded() => rig.Record(_ =>
            {
                if (change != "first water") pools(change == "replaced targets");
                else rig.Scene.Post.Water.WaterColumnLight = false;
            });

            void Changed()
            {
                rig.Scene.Post.Hdr.Enabled = change == "replaced targets";
                pools(true);
            }
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void TheColumnCopyLivesAsLongAsManagedKeepsIt(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var other = NativeRendererParityTests.OpenCandidate();
        using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(extent));
        using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
        var managed = Walk(RendererKind.Managed);
        Assert.Equal([1, 0, 1, 1, 0, 0, 1], managed.ConvertAll(step => step.Copies));
        Assert.Equal(managed, Walk(RendererKind.Native));

        List<(WaterColumnDiagnostics Light, int Copies)> Walk(RendererKind renderer)
        {
            using var rig = new Rig(gpu, extent, renderer);
            var scene = rig.Scene;
            var pools = Pools(scene);
            // Every placeholder of either renderer exists after a frame that lights the column and one that does not.
            Settle(lit: true);
            Settle(lit: false);
            List<(WaterColumnDiagnostics, int)> steps = [];
            foreach (var step in NativeRendererWaterColumnTests.Path)
            {
                NativeRendererWaterColumnTests.Apply(scene, step);
                uint without = Settle(lit: false), with = Settle(step.Lit);
                var light = scene.WaterColumnLightDiagnostics;

                scene.Begin();
                pools(!step.Lit);
                scene.PrepareFrame(extent, extent);
                if (renderer == RendererKind.Native)
                {
                    rig.RecordRefused(draw: _ => pools(!step.Lit), host: foreignTarget);
                    Assert.Equal(with, rig.Live().Images);
                }
                Assert.Equal(light, scene.WaterColumnLightDiagnostics);
                Assert.Equal(with, Settle(step.Lit));
                steps.Add((scene.WaterColumnLightDiagnostics, checked((int)(with - without))));
            }
            rig.Close();
            return steps;

            // Managed frees a retired image two frames later, once the GPU is done with it.
            uint Settle(bool lit)
            {
                uint images = 0;
                for (int i = 0; i < 4; i++)
                {
                    rig.Record(_ => pools(lit));
                    images = rig.Live().Images;
                }
                return images;
            }
        }
    }

    // A pool on each grid route and one the view never reaches, over a bed.
    static Action<bool> Pools(Scene3D scene)
    {
        var water = scene.Post.Water;
        (water.GridMode, water.SwellAmplitude, water.SwellWavelength) = (WaterGridMode.Clipmap, .03f, 3f);
        var floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
        var still = new WaterLook { SwellAmplitude = 0f };
        var at = scene.Camera.Target;
        return lit =>
        {
            water.WaterColumnLight = lit;
            scene.EffectTimeSeconds = .5f;
            scene.Draw(floor, Matrix4x4.CreateTranslation(at - Vector3.UnitY), new Color(.7f, .5f, .3f));
            scene.DrawWater(new WaterPlane(at.X - 1f, at.Y, at.Z, 1.5f, floorY: at.Y));
            scene.DrawWater(new WaterPlane(at.X + 1f, at.Y + .05f, at.Z, 1f, look: still, floorY: at.Y + .05f));
            scene.DrawWater(new WaterPlane(at.X + 500f, at.Y, at.Z, 1f, look: still, floorY: at.Y));
        };
    }
}
