using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // The image of the bodies is larger than the upload buffers a device keeps, so its upload is the first to create one.
    [NativeRendererFaultTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedVolumeUploadKeepsTheRecordedLightAndTheRetryDraws(bool later)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var idle = new Rig(gpu, 48);
        var expected = Draw(refused: false);
        Assert.NotEqual(expected.Before, expected.After);
        var live = idle.Live();
        var retried = Draw(refused: true);
        Assert.Equal(expected.Before, retried.Before);
        Assert.Equal(expected.After, retried.After);
        Assert.Equal(live, idle.Live());
        idle.Close();

        (byte[] Before, byte[] After) Draw(bool refused)
        {
            using var rig = new Rig(gpu, 48);
            rig.ResetsUploadPool = true;
            var scene = rig.Scene;
            var ponds = Ponds(scene);
            // The atlas of the key light exists after the first frames.
            for (int i = 0; i < 3; i++) Recorded();
            var recorded = rig.Pixels();
            var light = (scene.WaterVolumeClusters, scene.PointLightClusters);
            Assert.Equal(later ? 1 : 0, scene.WaterVolumeClusters.RecordCount);
            if (refused)
            {
                scene.Begin();
                Changed();
                Assert.False(rig.TryRecordView(FailNextBufferCreation));
                Assert.Equal(light, (scene.WaterVolumeClusters, scene.PointLightClusters));
                Recorded();
                Assert.Equal(recorded, rig.Pixels());
            }
            rig.Record(_ => Changed());
            Assert.Equal(2, scene.WaterVolumeClusters.RecordCount);
            Assert.NotEqual(light.PointLightClusters, scene.PointLightClusters);
            var pixels = rig.Pixels();
            rig.Close();
            return (recorded, pixels);

            void Recorded() => rig.Record(_ => ponds(later ? 1 : 0, 1f));

            void Changed() => ponds(2, 3f);
        }
    }

    /// <summary>Two ponds, of which some dim the floor below them, and two lights.</summary>
    static Action<int, float> Ponds(Scene3D scene)
    {
        var water = scene.Post.Water;
        (water.SwellAmplitude, water.AbsorptionPerMetre) = (0f, new Color(.9f, .4f, .2f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
        var at = scene.Camera.Target;
        return (dimming, reach) =>
        {
            scene.Draw(floor, Matrix4x4.CreateTranslation(at - Vector3.UnitY), new Color(.7f, .5f, .3f));
            for (int i = 0; i < 2; i++)
            {
                scene.AddLight(at + new Vector3(i - .5f, 0f, .5f), new Color(.4f, .6f, 1f), reach, .6f);
                scene.DrawWater(new WaterPlane(at.X - .8f + 1.6f * i, at.Y, at.Z, .8f, floorY: at.Y - 2f,
                    look: new WaterLook { UnderwaterSunlight = i < dimming }));
            }
        };
    }
}
