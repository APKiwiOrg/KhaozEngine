using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Tile and splat ground of every program among rigid meshes and a prop, queued so that runs of one kind are apart.</summary>
internal sealed class TileGroundStage
{
    internal const int Frames = 6;
    const int Unloaded = 3;
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
    static readonly Color Warm = new(1f, .9f, .8f);

    readonly Scene3D _scene;
    readonly Vector3 _origin;
    readonly bool _marked, _perspective;
    readonly MeshHandle _floor, _box, _sheet, _plain, _flat, _relief, _hex, _wall;
    readonly Scene3D.PropHandle _prop;
    readonly Scene3D.TileGroundMaterialHandle _plainSet, _reliefSet;
    readonly MeshHandle _hill, _flats, _bed, _orphanHill;
    readonly Scene3D.SplatMaterialHandle _splatSet, _flatSplatSet, _orphanSplatSet;
    Scene3D.TileGroundMaterialHandle _visitorSet;
    MeshHandle _visitor;

    internal TileGroundStage(Scene3D scene, string row)
    {
        _scene = scene;
        _marked = row is "bloom" or "occluded" or "ortho" or "combined";
        _perspective = row != "ortho";
        var post = scene.Post;
        if (row is "resolved" or "combined")
            NativeRendererResolveTests.Resolving(scene, row == "resolved" ? TemporalUpscale.Native : TemporalUpscale.Performance);
        else
        {
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = row == "ortho" ? BackgroundMode.Sky : BackgroundMode.Solid;
            post.Quality.AntiAliasing = row == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
        }
        post.Hdr.Enabled = row != "ldr";
        post.Bloom.Enabled = row == "bloom";
        post.AmbientOcclusion.Enabled = row is "occluded" or "combined";
        post.Atmosphere.Enabled = row == "ortho";
        post.LightDirection = new Vector3(-.5f, -.8f, -.35f);
        scene.RenderOrigin = _origin = row == "origin" ? FarOrigin : Vector3.Zero;
        scene.TerrainCastsShadows = _marked;

        _floor = scene.LoadMesh(MeshPrimitives.Tile(60f, .1f));
        _box = scene.LoadMesh(MeshPrimitives.Box(.5f));
        _plainSet = TileGroundSamples.LoadPlainSet(scene, Warm, .3f);
        _reliefSet = TileGroundSamples.LoadReliefSet(scene);
        _visitorSet = LoadVisitorSet();
        _plain = scene.LoadMesh(TileGroundSamples.Patch(new(0, 1, 2, 3), overlay: 2, rise: 0f), _plainSet);
        _sheet = scene.LoadMesh(TileGroundSamples.Sheet());
        _flat = scene.LoadMesh(TileGroundSamples.PlainPatch(), _reliefSet);
        _relief = scene.LoadMesh(TileGroundSamples.ReliefPatch(), _reliefSet);
        _hex = scene.LoadMesh(TileGroundSamples.HexPatch(), _reliefSet);
        _wall = scene.LoadMesh(TileGroundSamples.Patch(new(6, 6, 2, 2), overlay: 0, rise: 2f), _reliefSet);
        _visitor = scene.LoadMesh(TileGroundSamples.Patch(new(1, 0, 3, 2), overlay: 0, rise: .3f), _visitorSet);
        _splatSet = SplatSamples.LoadSet(scene);
        _flatSplatSet = SplatSamples.LoadSet(scene, new TerrainSamplerConfig(GpuSamplerFilter.MinPointMagPointMipPoint, 1, 0), SplatProjection.PlanarXz);
        _orphanSplatSet = SplatSamples.LoadSet(scene);
        _hill = scene.LoadMesh(SplatSamples.Chunk(1.1f), _splatSet);
        _flats = scene.LoadMesh(SplatSamples.Chunk(.3f), _flatSplatSet);
        _bed = scene.LoadMesh(SplatSamples.Chunk(0f), _splatSet);
        _orphanHill = scene.LoadMesh(SplatSamples.Chunk(.4f), _orphanSplatSet);
        _prop = scene.LoadProp(PropStage.Parts());
    }

    /// <summary>Each set that stays loaded, beside the uniforms C# made for it.</summary>
    internal IEnumerable<(GroundSlot Material, Vector4[] Uniforms)> Uniforms =>
    [
        (new(_plainSet.ListIndex, Splat: false), TileGroundMaterialConfig.BuildParams(TileGroundSamples.PlainLayers(Warm), .3f)),
        (new(_reliefSet.ListIndex, Splat: false), TileGroundMaterialConfig.BuildReliefParams(TileGroundSamples.ReliefLayers(), .2f)),
        (new(_splatSet.ListIndex, Splat: true), Lanes(SplatSamples.Uniforms())),
        (new(_flatSplatSet.ListIndex, Splat: true), Lanes(SplatSamples.Uniforms(SplatProjection.PlanarXz))),
    ];

    static Vector4[] Lanes(SplatParamsData uniforms) => MemoryMarshal.Cast<SplatParamsData, Vector4>(new ReadOnlySpan<SplatParamsData>(in uniforms)).ToArray();

    internal void Draw(int frame) => Draw(frame, lit: true);

    internal void Draw(int frame, bool lit)
    {
        var target = _origin + new Vector3(frame * .05f, .3f, .1f);
        if (_perspective)
            _scene.CameraOverride = new FlyCamera3D
            {
                Position = target + new Vector3(.4f, 5.4f, 7.9f), Yaw = MathF.PI + .07f, Pitch = -.64f, FieldOfView = .95f, FarPlane = 200f,
            };
        else
        {
            _scene.Camera.Azimuth = .45f;
            _scene.Camera.Frame(target + 1.1f * Vector3.UnitZ, new Vector3(6.4f, 1.6f, 7.2f));
        }
        _scene.EffectTimeSeconds = frame / 30f;
        if (lit)
        {
            _scene.AddLight(World(1.4f, 2.4f, 1.1f).Translation, new Color(1f, .8f, .5f), 6f, 1.4f, LightShadow.Static(1));
            _scene.AddLight(World(-1.6f + frame * .06f, 2.2f, .9f).Translation, new Color(.5f, .7f, 1f), 6f, 1f, LightShadow.Dynamic);
        }

        // Three meshes of the same triangles in the wrong order. The tiles are drawn last and cover the others, and
        // where they are missing the splat bed covers the sheet.
        _scene.Draw(_plain, World(-2.6f, .1f, 1.4f));
        foreach (var at in new[] { new Vector3(-2.6f, .1f, 1.4f), new Vector3(.2f, .1f, 3.8f) })
        {
            _scene.Draw(_bed, World(at.X, at.Y, at.Z));
            _scene.Draw(_sheet, World(at.X, at.Y, at.Z), new Color(1f, 0f, 1f));
        }
        _scene.Draw(_hill, World(-2.6f, .02f, 3.8f));
        _scene.Draw(new RigidInstanceDraw(_flats, Matrix4x4.CreateRotationY(-.1f * frame) * World(2.9f, .02f, 3.8f)) { Motion = MotionKey.From(2) });
        _scene.Draw(_relief, World(0f, .02f, -1.4f));
        _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
        _scene.Draw(new RigidInstanceDraw(_hex, Matrix4x4.CreateRotationY(.1f * frame) * World(.1f, .03f, 1.5f))
            { Motion = MotionKey.From(1) });
        _scene.Draw(_prop, Matrix4x4.CreateScale(.8f) * World(1.4f, .2f, .5f), new Color(.9f, .85f, .8f));
        _scene.Draw(_flat, World(2.7f, .04f, 1.4f));
        for (int i = 0; i < 3; i++)
            _scene.Draw(_box, World(-1.2f + 1.1f * i, .9f, 1f), new Color(.8f, .4f, .3f));
        // Between two instances in view stands one that is not.
        foreach (var at in new[] { new Vector2(-2.7f, -1.4f), new Vector2(400f, 0f), new Vector2(2.7f, -1.4f) })
            _scene.Draw(new RigidInstanceDraw(_wall, World(at.X, .02f, at.Y)) { Motion = MotionKey.From((ulong)(at.X + 500f)) });
        // This one only casts, the next one fades there and nowhere else.
        _scene.Draw(new RigidInstanceDraw(_wall, Matrix4x4.CreateScale(.5f) * World(-.4f, 1.4f, 2.4f)) { ShadowOnly = true });
        _scene.Draw(new RigidInstanceDraw(_flat, Matrix4x4.CreateScale(.5f) * World(1.3f, 1.2f, -.4f))
            { Dissolve = .5f, DissolveEdgeWidth = .05f });
        DrawVisitor(frame);
        if (!_marked) return;
        _scene.AddShadowBlob(new ShadowBlob(World(.3f, .6f, 1.6f).Translation, _origin.Y + .1f, .7f, .8f, .1f * frame));
        for (int i = 0; i < 4; i++) _scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));
    }

    // The set leaves after its mesh is queued. A mesh whose set is gone casts and draws nothing.
    void DrawVisitor(int frame)
    {
        if (frame == Unloaded + 2)
        {
            _scene.UnloadMesh(_visitor);
            _visitorSet = LoadVisitorSet();
            _visitor = _scene.LoadMesh(TileGroundSamples.Patch(new(3, 0, 1, 2), overlay: 1, rise: .3f), _visitorSet);
        }
        _scene.Draw(_visitor, Matrix4x4.CreateScale(.45f) * World(-1.3f, 1.3f, 0f));
        _scene.Draw(_orphanHill, Matrix4x4.CreateScale(.45f) * World(2.4f, 1.5f, .2f));
        if (frame != Unloaded) return;
        _scene.UnloadTileGroundMaterial(_visitorSet);
        _scene.UnloadSplatMaterial(_orphanSplatSet);
    }

    Scene3D.TileGroundMaterialHandle LoadVisitorSet() => TileGroundSamples.LoadPlainSet(_scene, new Color(.4f, .6f, 1f), 0f);

    Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));
}
