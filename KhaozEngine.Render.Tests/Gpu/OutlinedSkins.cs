using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Posed bodies on the highlight stage, and target outlines of every kind that skinned parts can ask for.</summary>
internal sealed class OutlinedSkins
{
    // The first two groups fit the four palettes and the 256 vertices of a first buffer, and all of them outgrow both.
    internal const int FewGroups = 2, ManyGroups = 8;
    static readonly (int Parts, int Skins, int Groups)[] Drawn =
        [(1, 1, 1), (2, 1, 1), (2, 1, 1), (1, 1, 1), (1, 1, 1), (2, 2, 1), (2, 2, 1), (0, 0, 0)];
    const int BareOutline = 4, Bodies = 9, UnposableVertex = 7, Rings = 13, Sides = 8;

    /// <summary>The deformed vertices of one body.</summary>
    internal const int PoseBytes = Rings * Sides * PairedOutlinePoses.VertexBytes;

    readonly Scene3D _scene;
    readonly HighlightStage _stage;
    readonly MeshHandle _wall;
    readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.22f, 1.5f, Rings - 1, Sides, 4, Axis.Y);
    readonly SkinnedMeshHandle _plain, _sheer, _half, _displaced;
    SkinnedMeshHandle _unposable;

    internal OutlinedSkins(Scene3D scene, HighlightStage stage)
    {
        (_scene, _stage) = (scene, stage);
        _wall = scene.LoadMesh(MeshPrimitives.Box());
        _plain = scene.LoadSkinnedMesh(_tube);
        const int texels = AlphaCutoutShadowGpuTests.TexN;
        _sheer = scene.LoadSkinnedMesh(_tube, new Scene3D.SurfaceMaps(
            scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
        var indices = _tube.Indices32.AsSpan();
        _half = scene.CreateSkinnedMeshView(_sheer, indices[..(indices.Length / 6 * 3)]);
        _displaced = scene.CreateSkinnedMeshView(_plain, indices[3..],
            _tube.Vertices.Select(vertex => vertex.Position * new Vector3(1.5f, .8f, 1.5f)).ToArray());
    }

    /// <summary>The parts, the skins among them and the groups that the first groups of a frame draw.</summary>
    internal static (int Parts, int Skins, int Groups) DrawnBy(int groups)
    {
        var (parts, skins, drawn) = (0, 0, 0);
        foreach (var row in Drawn.AsSpan(0, groups)) (parts, skins, drawn) = (parts + row.Parts, skins + row.Skins, drawn + row.Groups);
        return (parts, skins, drawn);
    }

    /// <summary>Draws the bodies, lit by three lights when asked to, and then the first groups.</summary>
    internal void Draw(int frame, int groups, bool lights = false)
    {
        // Stands between the camera and the first body, and hides one side of it.
        _scene.Draw(_wall, Matrix4x4.CreateScale(.3f, .6f, .3f) * Matrix4x4.CreateTranslation(
            Place(0, frame).Translation + new Vector3(.15f, .9f, 0f) - _scene.Camera.Forward * .8f), new Color(.1f, .3f, .8f));
        for (int i = 0; lights && i < 3; i++)
            _scene.AddLight(_stage.World(i - 1f, 2f, 1f).Translation, new Color(1f, .8f, .6f), 6f, 1.2f,
                i == 0 ? LightShadow.Static(1) : i == 1 ? LightShadow.Dynamic : default);
        for (int i = 0; i < Bodies; i++)
        {
            if (i == BareOutline) continue;
            bool eroding = i is 7 or 8;
            _scene.DrawSkinned(new SkinnedInstanceDraw(Mesh(i), Place(i, frame))
            {
                Tint = new Color(.3f + i % 3 * .2f, .7f, .3f + i % 2 * .3f), Motion = MotionKey.From((ulong)i + 60),
                Dissolve = eroding ? .45f : 0f, DissolveComplement = i == 8 ? 1f : 0f,
            }, i == 3 ? _tube.RestPose : Pose(i, frame));
        }
        DrawOutlines(frame, groups);
    }

    /// <summary>Queues the first groups. Every frame ends with another one, whose masks stay readable.</summary>
    internal void DrawOutlines(int frame, int groups)
    {
        for (int i = 0; i < groups; i++) DrawGroup((i + frame) % groups, frame);
    }

    void DrawGroup(int kind, int frame)
    {
        var occlusion = kind is 2 or 5 ? MeshOutlineOcclusion.None : MeshOutlineOcclusion.SceneDepth;
        var group = _scene.BeginMeshOutline(new Color(1f - kind * .1f, .2f + kind * .1f, kind % 2, 1f - kind % 3 * .2f), 1.5f + kind % 3, occlusion);
        switch (kind)
        {
            case 0:
                Outline(0);
                break;
            case 1:
                Outline(1);
                _scene.DrawMeshOutline(group, _stage.Mesh(1), _stage.Placement(1, frame));
                break;
            case 2:
                _scene.DrawMeshOutline(group, _stage.Mesh(2), _stage.Placement(2, frame));
                Outline(2);
                break;
            case 3:
                Outline(3);
                break;
            case 4:
                Outline(BareOutline);
                break;
            case 5:
                Outline(5);
                Outline(6);
                break;
            case 6:
                Dissolved(7, .45f, dissolveComplement: false);
                Dissolved(8, .45f, dissolveComplement: true);
                break;
            default:
                Dissolved(1, 1f, dissolveComplement: false);
                Dissolved(2, 0f, dissolveComplement: true);
                break;
        }

        void Outline(int body) => _scene.DrawSkinnedOutline(group, Mesh(body), Pose(body, frame), Place(body, frame));

        void Dissolved(int body, float dissolve, bool dissolveComplement) => _scene.DrawSkinnedOutlineDissolved(
            group, Mesh(body), Pose(body, frame), Place(body, frame), dissolve, dissolveComplement);
    }

    /// <summary>Queues outlines of a skin that is gone before the frame is prepared, alone and beside a live part.</summary>
    internal void DrawUnloaded(int frame)
    {
        var skin = _scene.LoadSkinnedMesh(_tube);
        _scene.DrawSkinnedOutline(skin, Pose(1, frame), Place(1, frame), Color.White, 2f);
        var mixed = _scene.BeginMeshOutline(new Color(.2f, 1f, .4f), 2f);
        _scene.DrawSkinnedOutline(mixed, skin, Pose(2, frame), Place(2, frame));
        _scene.DrawMeshOutline(mixed, _stage.Mesh(0), _stage.Placement(0, frame));
        _scene.UnloadSkinnedMesh(skin);
    }

    /// <summary>Queues an outline, without its body, of a skin whose vertex needs a bone past every palette.</summary>
    internal void DrawUnposable()
    {
        var vertices = (SkinnedVertex[])_tube.Vertices.Clone();
        vertices[UnposableVertex].BoneIndices.W = SkinningMath.MaxBonesPerDraw;
        _unposable = _scene.LoadSkinnedMesh(new SkinnedGltfMesh(vertices, _tube.Indices32, _tube.InverseBind, _tube.RestPose));
        _scene.DrawSkinnedOutline(_unposable, _tube.RestPose, Place(1, 0), Color.White, 2f);
    }

    internal void AssertRefused(NativeRendererException refusal)
    {
        Assert.Equal(NativeRendererRefusal.SkinBoneIndex, refusal.Reason);
        Assert.Equal(((uint)UnposableVertex, (ulong)SkinningMath.MaxBonesPerDraw, NativeSceneAssets.SkinKey(_unposable)),
            (refusal.DescriptorValue, refusal.Expected, refusal.Actual));
    }

    SkinnedMeshHandle Mesh(int body) => body switch { 2 => _half, 5 => _sheer, 6 => _displaced, _ => _plain };

    Matrix4x4[] Pose(int body, int frame) => MotionTestScene.Bent(_tube, .12f + body * .05f + frame * .03f);

    Matrix4x4 Place(int body, int frame) => Matrix4x4.CreateRotationY(body * .7f)
        * _stage.World((body % 3 - 1) * 1.5f + body / 3 * .3f + frame * .03f, 0f, (body / 3 - 1) * 1.2f);
}
