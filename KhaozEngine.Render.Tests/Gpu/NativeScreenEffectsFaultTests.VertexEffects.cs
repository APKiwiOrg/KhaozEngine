using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData("billboard", "first", DelayBufferFailure, 1)]
    [InlineData("billboard", "first", DelayBufferFailure, 2)]
    [InlineData("billboard", "first", DelayBufferFailure, 3)]
    [InlineData("billboard", "first", DelayPipelineFailure, 1)]
    [InlineData("billboard", "first", DelayPipelineFailure, 2)]
    [InlineData("billboard", "first", DelayDescriptorFailure, 1)]
    [InlineData("billboard", "first", DelayDescriptorFailure, 2)]
    [InlineData("billboard", "growth", DelayBufferFailure, 1)]
    [InlineData("beam", "first", DelayBufferFailure, 1)]
    [InlineData("beam", "first", DelayBufferFailure, 2)]
    [InlineData("beam", "first", DelayPipelineFailure, 1)]
    [InlineData("beam", "first", DelayDescriptorFailure, 1)]
    [InlineData("beam", "motion", DelayPipelineFailure, 1)]
    [InlineData("beam", "growth", DelayBufferFailure, 1)]
    [InlineData("trail", "first", DelayBufferFailure, 1)]
    [InlineData("trail", "first", DelayBufferFailure, 2)]
    [InlineData("trail", "first", DelayBufferFailure, 3)]
    [InlineData("trail", "first", DelayPipelineFailure, 1)]
    [InlineData("trail", "first", DelayPipelineFailure, 2)]
    [InlineData("trail", "first", DelayDescriptorFailure, 1)]
    [InlineData("trail", "first", DelayDescriptorFailure, 2)]
    [InlineData("trail", "motion", DelayPipelineFailure, 1)]
    [InlineData("trail", "motion", DelayPipelineFailure, 2)]
    [InlineData("trail", "growth", DelayBufferFailure, 1)]
    [InlineData("overlay mesh", "first", DelayBufferFailure, 1)]
    [InlineData("overlay mesh", "first", DelayPipelineFailure, 1)]
    [InlineData("overlay mesh", "first", DelayDescriptorFailure, 1)]
    [InlineData("overlay mesh", "motion", DelayPipelineFailure, 1)]
    [InlineData("overlay mesh", "growth", DelayBufferFailure, 1)]
    [InlineData("overlay mesh", "growth", DelayDescriptorFailure, 1)]
    [InlineData("textured billboard", "first", DelayBufferFailure, 1)]
    [InlineData("textured billboard", "first", DelayBufferFailure, 2)]
    [InlineData("textured billboard", "first", DelayPipelineFailure, 1)]
    [InlineData("textured billboard", "first", DelayPipelineFailure, 2)]
    [InlineData("textured billboard", "first", DelayDescriptorFailure, 1)]
    [InlineData("textured billboard", "first", DelayDescriptorFailure, 2)]
    [InlineData("textured billboard", "motion", DelayPipelineFailure, 1)]
    [InlineData("textured billboard", "motion", DelayPipelineFailure, 2)]
    [InlineData("textured billboard", "growth", DelayBufferFailure, 1)]
    public void RefusedVertexEffectPreservesTheLastFrameAndRetries(string effect, string route, byte fault, int creation)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 64);
        var scene = rig.Scene;
        scene.Camera.Frame(Vector3.Zero, new Vector3(5, 3, 5));
        scene.Post.Atmosphere.Enabled = true;
        if (route == "motion")
        {
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            scene.ForceTemporalForTests = true;
        }
        bool growth = route == "growth";
        var floor = scene.LoadMesh(MeshPrimitives.Tile(20f, .1f));
        var overlay = effect == "overlay mesh"
            ? scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.1f, .8f, 1f, .6f), wide: false)) : default;
        var texture = effect == "textured billboard"
            ? scene.LoadTexture([220, 170, 50, 195], 1, 1, TextureMipPolicy.None) : default;
        var secondTexture = effect == "textured billboard"
            ? scene.LoadTexture([50, 210, 220, 195], 1, 1, TextureMipPolicy.None) : default;
        rig.Record(DrawBackdrop);
        if (growth) rig.Record(target => Draw(target, 1));
        var previous = rig.Pixels();
        var stats = scene.LastFrameStats;
        var live = (rig.Live(), rig.LiveBuffers());

        scene.Begin();
        Draw(scene, growth ? 46 : 1);
        Assert.False(rig.TryRecordView(fault, creation));
        Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        Assert.Equal(stats, scene.LastFrameStats);
        Assert.Equal(previous, rig.Pixels());

        if (growth)
        {
            rig.Record(target => Draw(target, 1));
            Assert.Equal(previous, rig.Pixels());
        }
        rig.Record(target => Draw(target, growth ? 46 : 1));
        Assert.NotEqual(previous, rig.Pixels());
        if (growth) Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        rig.Close();

        void DrawBackdrop(Scene3D target) =>
            target.Draw(floor, Matrix4x4.CreateTranslation(0f, -1f, 0f), new Color(.08f, .08f, .1f));

        void Draw(Scene3D target, int copies)
        {
            DrawBackdrop(target);
            if (effect == "billboard") NativeRendererVertexEffectsTests.DrawBillboards(target, Vector3.Zero, copies);
            else if (effect == "beam") NativeRendererVertexEffectsTests.DrawBeams(target, Vector3.Zero, copies);
            else if (effect == "trail") NativeRendererVertexEffectsTests.DrawTrails(target, Vector3.Zero, copies);
            else
                for (int i = 0; i < copies; i++)
                {
                    var position = new Vector3((i % 7) * .25f, .7f, (i / 7) * .27f);
                    if (effect == "overlay mesh") target.DrawOverlayMesh(overlay, Matrix4x4.CreateTranslation(position));
                    else
                    {
                        target.DrawBillboard(texture, position, .45f, Color.White);
                        target.DrawBillboard(secondTexture, position + Vector3.UnitZ * .1f, .45f, Color.White,
                            BillboardBlend.Additive);
                    }
                }
        }
    }
}
