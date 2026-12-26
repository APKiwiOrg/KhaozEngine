using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A house in the sun and lamplight, whose walls, roof and props opt in to an interior cut one by one.</summary>
internal sealed class InteriorCutStage
{
    internal const int Width = 176, Height = 120;
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);

    readonly Scene3D _scene;
    readonly Vector3 _at;
    readonly RenderAnchor _anchor;
    readonly FlyCamera3D? _camera;
    readonly MeshHandle _floor, _box, _sheet;

    internal InteriorCutStage(Scene3D scene, string row)
    {
        _scene = scene;
        _at = Centre(row);
        _anchor = new((long)_at.X + 1, 0, (long)_at.Z - 1);
        var post = scene.Post;
        if (row == "resolved") NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Performance);
        else
        {
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.Quality.AntiAliasing = row == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
        }
        post.Hdr.Enabled = row != "ldr";
        post.Bloom.Enabled = row == "bloom";
        post.BackgroundColor = new Color(.1f, .13f, .2f, 1f);
        post.LightDirection = new Vector3(-.35f, -.8f, .3f);
        scene.RenderOrigin = _at;
        if (row != "orthographic")
            scene.CameraOverride = _camera = new FlyCamera3D
            {
                AspectRatio = (float)Width / Height, NearPlane = .1f, FarPlane = 80f, Pitch = -.5f,
            };
        _floor = scene.LoadMesh(MeshPrimitives.Tile(16f, .1f));
        _box = scene.LoadMesh(MeshPrimitives.Box());
        const int texels = AlphaCutoutShadowGpuTests.TexN;
        _sheet = scene.LoadMesh(MeshPrimitives.Plane(1.1f, 1.1f), new Scene3D.SurfaceMaps(
            scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
    }

    internal static Vector3 Centre(string row) => row == "origin" ? FarOrigin : Vector3.Zero;

    /// <summary>A room that ends inside the house and a porch at the edge of the window. A step moves the window along x, and both within it.</summary>
    internal static InteriorHeightField Field(Vector3 at, float step = 0f, int cells = 32)
    {
        var from = new Vector2(at.X - 3f + step, at.Z - 3f);
        // Without a move of their own the rooms would give every step the same texels.
        var rooms = from + new Vector2(MathF.Abs(step), 0f);
        return InteriorHeightFieldBuilder.Build(
        [
            new InteriorVolume { Outline = Rectangle(3f, 1f, 5.75f, 4f), FloorY = at.Y, CeilingY = at.Y + 2.05f },
            new InteriorVolume { Outline = Rectangle(0f, 4.5f, .75f, 6f), FloorY = at.Y + .4f, CeilingY = at.Y + 3f },
        ], new InteriorWindow(from, .25f, cells), InteriorEncoding.For(at.Y, at.Y + 3f));

        Vector2[] Rectangle(float x0, float z0, float x1, float z1) =>
            [rooms + new Vector2(x0, z0), rooms + new Vector2(x1, z0), rooms + new Vector2(x1, z1), rooms + new Vector2(x0, z1)];
    }

    /// <summary>Queues the house and what lights it. The frame only moves the camera and one prop.</summary>
    internal void Draw(int frame)
    {
        _scene.EffectTimeSeconds = frame / 30f;
        if (_camera is not null) _camera.Position = _at + new Vector3(.7f + .04f * frame, 4.6f, -6.4f);
        else _scene.Camera.Frame(_at + new Vector3(.4f + .04f * frame, .8f, 0f), new Vector3(7f, 3f, 6f));
        _scene.AddLight(_at + new Vector3(1.3f, 1.5f, .1f), new Color(1f, .8f, .5f), 6f, 1.6f, LightShadow.Static(1));
        _scene.AddLight(_at + new Vector3(-1.9f, 1.7f, 1.4f), new Color(.5f, .7f, 1f), 6f, 1.2f, LightShadow.Dynamic);

        _scene.Draw(_floor, World(Vector3.One, new(0f, -.05f, 0f)), new Color(.5f, .55f, .45f));
        Block(FrontWall, new Color(.8f, .6f, .4f), cut: true);
        Block(SideWall, new Color(.75f, .55f, .5f), cut: true);
        Block(World(new(3f, 1.2f, .2f), new(.6f, .6f, 1.4f)), new Color(.5f, .6f, .8f), cut: false);
        Block(Roof, new Color(.7f, .3f, .25f), cut: true);
        Block(Slider(frame), new Color(.3f, .7f, .4f), cut: true, MotionKey.From(3));
        Block(World(new(.8f), new(-3f, .6f, 2.2f)), new Color(.7f, .7f, .2f), cut: true);
        Block(Apart, new Color(.2f, .7f, .8f), cut: true);
        Block(Table, new Color(.9f, .85f, .8f), cut: false);
        _scene.Draw(new RigidInstanceDraw(_box, World(new(.6f, 1.8f, .6f), new(-.1f, 2.4f, -.9f)))
        { CutInsideInteriors = true, ShadowOnly = true });
        _scene.Draw(new RigidInstanceDraw(_box, World(new(.9f, .7f, .5f), new(.1f, 1.1f, .6f)))
        { Tint = new Color(.8f, .3f, .7f), CutInsideInteriors = true, Dissolve = .4f, DissolveEdgeWidth = .06f, DissolveEdgeColor = Color.White });
        _scene.Draw(new RigidInstanceDraw(_sheet, Matrix4x4.CreateRotationX(-.9f) * World(Vector3.One, new(-.15f, 1.5f, -.2f)))
        { Tint = new Color(.6f, .8f, .3f), CutInsideInteriors = true });
        _scene.DrawAnchored(new RigidInstanceDraw(_box, Matrix4x4.CreateScale(1.4f, .5f, .4f) * Matrix4x4.CreateTranslation(-1f, .5f, 1.6f))
        { Tint = new Color(.4f, .3f, .7f), CutInsideInteriors = true }, _anchor);
        DrawHighlights();
    }

    void DrawHighlights()
    {
        _scene.DrawMeshSilhouette(_box, FrontWall, new Color(1f, .9f, .1f), .06f, cutInsideInteriors: true);
        _scene.DrawMeshSilhouette(_box, Table, new Color(.2f, 1f, .9f), .05f);
        _scene.DrawMeshSilhouette(_box, World(new(.8f), new(-3f, .6f, 2.2f)), new Color(1f, .4f, .9f), .1f, cutInsideInteriors: true);

        var walls = _scene.BeginMeshOutline(new Color(1f, .2f, .1f), 2f);
        _scene.DrawMeshOutlineDissolved(walls, _box, SideWall, 0f, dissolveComplement: false, cutInsideInteriors: true);
        _scene.DrawMeshOutline(walls, _box, Table);
        var apart = _scene.BeginMeshOutline(new Color(.3f, .4f, 1f), 1.5f);
        _scene.DrawMeshOutlineDissolved(apart, _box, Apart, 0f, dissolveComplement: false, cutInsideInteriors: true);
        var roof = _scene.BeginMeshOutline(new Color(.2f, 1f, .3f), 3f, MeshOutlineOcclusion.None);
        _scene.DrawMeshOutlineDissolved(roof, _box, Roof, .3f, dissolveComplement: false, cutInsideInteriors: true);
        _scene.DrawMeshOutlineDissolved(roof, _box, FrontWall, 0f, dissolveComplement: false, cutInsideInteriors: true);
    }

    void Block(Matrix4x4 world, Color tint, bool cut, MotionKey motion = default) =>
        _scene.Draw(new RigidInstanceDraw(_box, world) { Tint = tint, CutInsideInteriors = cut, Motion = motion });

    Matrix4x4 FrontWall => World(new(4.6f, 1.8f, .2f), new(0f, .9f, -1.7f));
    Matrix4x4 SideWall => World(new(.2f, 1.8f, 3.4f), new(2.4f, .9f, -.3f));
    Matrix4x4 Roof => World(new(4f, .3f, 3.6f), new(.8f, 2f, -.2f));
    Matrix4x4 Table => World(new(.7f, .6f, .7f), new(1.2f, .3f, -.5f));
    Matrix4x4 Apart => World(new(.6f), new(-1.6f, .3f, -2.4f));
    Matrix4x4 Slider(int frame) => World(new(.7f), new(-.3f + .08f * frame, .35f, .2f));
    Matrix4x4 World(Vector3 size, Vector3 centre) => Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(_at + centre);
}
