using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData("idle")]
    [InlineData("prepared")]
    [InlineData("between frames")]
    public void UnpublishedBillboardTextureLeavesItsSets(string path)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 48);
        var scene = rig.Scene;
        scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 3f, 4f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(12f, .1f));
        rig.Record(DrawBackdrop);
        var background = rig.Pixels();
        var empty = rig.Live();
        var texture = scene.LoadTexture([255, 30, 120, 255], 1, 1, TextureMipPolicy.None);
        rig.Record(DrawBillboard);
        Assert.NotEqual(background, rig.Pixels());
        var live = rig.Live();
        Assert.True(live.DescriptorSets > empty.DescriptorSets);
        Assert.True(live.Images > empty.Images);

        if (path == "prepared")
        {
            scene.Begin();
            DrawBillboard(scene);
            scene.PrepareFrame(48, 48);
            scene.UnloadTexture(texture);
            rig.RecordView();
        }
        else
        {
            scene.UnloadTexture(texture);
            rig.Record(path == "idle" ? DrawBackdrop : DrawBillboard);
        }
        Assert.Equal(background, rig.Pixels());
        Assert.Equal(empty.DescriptorSets, rig.Live().DescriptorSets);
        for (int frame = 0; frame < 3; frame++)
        {
            rig.Record(DrawBackdrop);
            rig.Live();
        }
        Assert.Equal(empty, rig.Live());
        rig.Close();

        void DrawBackdrop(Scene3D target) => target.Draw(floor, Matrix4x4.CreateTranslation(0f, -1f, 0f), Color.White);

        void DrawBillboard(Scene3D target)
        {
            DrawBackdrop(target);
            target.DrawBillboard(texture, Vector3.Zero, 1f, Color.White);
        }
    }
}
