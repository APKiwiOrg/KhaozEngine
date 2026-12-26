using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData(false, DelayBufferFailure, 1)]
    [InlineData(false, DelayBufferFailure, 2)]
    [InlineData(false, DelayPipelineFailure, 1)]
    [InlineData(false, DelayDescriptorFailure, 1)]
    [InlineData(false, DelayImageFailure, 1)]
    [InlineData(false, DelayImageFailure, 2)]
    [InlineData(true, DelayBufferFailure, 1)]
    public void RefusedParticleResourceKeepsTheRecordedFrame(bool growth, byte fault, int creation)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 64);
        var scene = rig.Scene;
        scene.Camera.Frame(Vector3.Zero, new Vector3(5f, 3f, 5f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(12f, .1f));
        rig.Record(Backdrop);
        if (growth) rig.Record(target => Draw(target, 4));
        var previous = rig.Pixels();
        var stats = scene.LastFrameStats;
        var live = (rig.Live(), rig.LiveBuffers());

        scene.Begin();
        Draw(scene, growth ? 70 : 4);
        Assert.False(rig.TryRecordView(fault, creation));
        Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        Assert.Equal(stats, scene.LastFrameStats);
        Assert.Equal(previous, rig.Pixels());

        rig.Record(target => Draw(target, growth ? 70 : 4));
        Assert.NotEqual(previous, rig.Pixels());
        Assert.Equal(stats.Instances + (growth ? 66 : 4), scene.LastFrameStats.Instances);
        if (growth) Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        rig.Close();

        void Backdrop(Scene3D target) => target.Draw(floor, Matrix4x4.CreateTranslation(0f, -1f, 0f), Color.White);

        void Draw(Scene3D target, int count)
        {
            Backdrop(target);
            NativeRendererParticleTests.DrawShapes(target, Vector3.Zero, count);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("atlas")]
    [InlineData("motion")]
    [InlineData("resize")]
    public void IdleParticlePassDropsSetsForRetiredInputs(string change)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 64);
        var scene = rig.Scene;
        scene.Camera.Frame(Vector3.Zero, new Vector3(5f, 3f, 5f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(12f, .1f));
        var atlas = scene.LoadTexture([225, 80, 40, 180], 1, 1);
        var motion = scene.LoadTexture([163, 80, 0, 255], 1, 1);
        rig.Record(Backdrop);
        var idle = rig.Live();
        rig.Record(target =>
        {
            Backdrop(target);
            target.DrawParticle(new ParticleSprite
            {
                Position = Vector3.UnitY,
                Size = .55f,
                Color = Color.White,
                Flipbook = new ParticleFlipbook(atlas, 1, 1, motion),
            });
        });
        Assert.Equal(idle.DescriptorSets + 1, rig.Live().DescriptorSets);

        if (change == "atlas") scene.UnloadTexture(atlas);
        else if (change == "motion") scene.UnloadTexture(motion);
        else rig.View = 48;
        rig.Record(Backdrop);
        Assert.Equal(idle.DescriptorSets, rig.Live().DescriptorSets);
        rig.Close();

        void Backdrop(Scene3D target) => target.Draw(floor, Matrix4x4.CreateTranslation(0f, -1f, 0f), Color.White);
    }
}
