using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // The host target is refused in the last passes, after the record has drawn over the image that the frames around it keep.
    [NativeRendererFaultTheory]
    [InlineData("box under the sun")]
    [InlineData("skin under the sun")]
    [InlineData("box beside a lamp")]
    [InlineData("atmosphere")]
    public void ASubmittedRefusalCostsTheImageItDrewOver(string change)
    {
        const int Extent = 64;
        bool lamp = change == "box beside a lamp", atmosphere = change == "atmosphere";
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var other = NativeRendererParityTests.OpenCandidate();
        using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(Extent));
        using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
        using var rig = new Rig(gpu, Extent, shadows: new()
        {
            Mode = lamp || atmosphere ? ShadowMode.Off : ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2,
            PointShadows = new() { Enabled = lamp, FaceResolution = 128, MaxShadowedLights = 2, MaxStaticRebuildsPerFrame = 8 },
        });
        var scene = rig.Scene;
        var stage = new CastingStage(scene);
        var box = scene.LoadMesh(MeshPrimitives.Box(.6f));
        if (atmosphere)
        {
            scene.Post.Hdr.Enabled = scene.Post.Atmosphere.Enabled = true;
            scene.Post.Background = BackgroundMode.Sky;
            scene.CameraOverride = new FlyCamera3D { Position = new Vector3(0f, 1f, 4f), AspectRatio = 1f, Pitch = .2f };
        }
        var air = scene.Post.Atmosphere.RayleighScatteringPerKm;

        for (int i = 0; i < 2; i++) rig.Record(_ => Draw(changed: false));
        var recorded = rig.Pixels();
        scene.Begin();
        Draw(changed: true);
        Assert.False(rig.TryRecordView(fault: null, host: foreignTarget, submitRefused: true));

        rig.Record(_ => Draw(changed: false));
        Assert.Equal(recorded, rig.Pixels());
        rig.Record(_ => Draw(changed: true));
        Assert.NotEqual(recorded, rig.Pixels());
        rig.Close();

        void Draw(bool changed)
        {
            stage.Draw(0, casting: false);
            scene.Draw(box, Matrix4x4.CreateTranslation(-.8f, .5f, 0f), new Color(.7f, .5f, .3f));
            if (lamp) scene.AddLight(new Vector3(.4f, 2.6f, .8f), Color.White, 8f, 1.4f, LightShadow.Static(1));
            scene.Post.Atmosphere.RayleighScatteringPerKm = atmosphere && changed ? air * new Vector3(4f, 1f, .25f) : air;
            if (!changed || atmosphere) return;
            // Only its shadow shows, so the last comparison proves that the picture has it.
            if (change == "skin under the sun") stage.DrawSkin(3, casting: true, shadowOnly: true);
            else scene.DrawShadowOnly(box, Matrix4x4.CreateTranslation(.8f, .5f, 0f));
        }
    }
}
