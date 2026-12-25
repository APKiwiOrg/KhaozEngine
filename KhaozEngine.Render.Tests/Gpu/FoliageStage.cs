using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A meadow and a thicket around boxes in the sun and lamplight. The meadow is submitted twice, in another wind each time.</summary>
internal sealed class FoliageStage
{
    internal const int Width = 176, Height = 120;
    internal const long MeadowBytes = 168 * 96, ThicketBytes = 10 * 96;
    /// <summary>The cutouts of the meadow and the whole thicket.</summary>
    internal const int CastingPlants = 168 / 3 + 10;
    const int Row = 12;
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
    static readonly FoliageMotionProfile Stiff = new(.3f, .15f, .4f, .035f);

    readonly Scene3D _scene;
    readonly Vector3 _at;
    readonly bool _decals, _casts, _grounded;
    readonly FlyCamera3D? _camera;
    readonly MeshHandle _floor, _box, _blade, _shrub, _glow, _tiles, _terrain;
    FoliageBatch _meadow, _thicket;

    /// <summary>With casting, the cutouts of the meadow and all of the thicket cast. The blades never do.</summary>
    internal FoliageStage(Scene3D scene, string row, bool casts = false)
    {
        _scene = scene;
        _casts = casts;
        _at = Centre(row);
        _decals = row == "combined";
        _grounded = Grounded(row);
        var post = scene.Post;
        if (row is "resolved" or "combined")
            NativeRendererResolveTests.Resolving(scene, row == "resolved" ? TemporalUpscale.Native : TemporalUpscale.Performance);
        else
        {
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.Quality.AntiAliasing = row == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
        }
        post.Hdr.Enabled = row != "ldr";
        post.Bloom.Enabled = row is "bloom" or "combined";
        post.AmbientOcclusion.Enabled = row is "occluded" or "combined";
        post.Atmosphere.Enabled = row == "atmosphere";
        post.BackgroundColor = new Color(.1f, .13f, .2f, 1f);
        post.LightDirection = new Vector3(-.35f, -.8f, .3f);
        scene.RenderOrigin = _at;
        if (row != "orthographic")
            scene.CameraOverride = _camera = new FlyCamera3D
            {
                AspectRatio = (float)Width / Height, NearPlane = .1f, FarPlane = 80f, Pitch = -.42f,
            };

        _floor = scene.LoadMesh(MeshPrimitives.Tile(24f, .1f));
        _box = scene.LoadMesh(MeshPrimitives.Box());
        _blade = scene.LoadMesh(Painted(MeshPrimitives.Tile(.07f, .6f), new(.35f, .75f, .2f, 1f)));
        const int texels = AlphaCutoutShadowGpuTests.TexN;
        Card = scene.LoadMesh(Sprig(), new Scene3D.SurfaceMaps(
            scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
        // Tangents alone keep a mesh without maps on the textured program.
        _shrub = scene.LoadMesh(MeshOps.WithTangents(Painted(MeshPrimitives.Cone(.24f, .55f, 7), new(.2f, .5f, .3f, 1f))));
        _glow = scene.LoadMesh(Sprig(), new Scene3D.SurfaceMaps(default, default, default, 0f, default, new Vector3(1.6f, .7f, .2f)));
        _meadow = Sow();
        _thicket = Plant();
        if (!_grounded) return;
        _tiles = scene.LoadMesh(TileGroundSamples.Patch(new(0, 1, 2, 3), overlay: 2, rise: 0f), TileGroundSamples.LoadPlainSet(scene, Color.White, .3f));
        _terrain = scene.LoadMesh(SplatSamples.Chunk(.25f), SplatSamples.LoadSet(scene));
    }

    internal static Vector3 Centre(string row) => row == "origin" ? FarOrigin : Vector3.Zero;

    /// <summary>Whether the plants of a row stand on tile ground and splat terrain.</summary>
    internal static bool Grounded(string row) => row is "bloom" or "combined";

    /// <summary>The cutout mesh, which only the meadow holds.</summary>
    internal MeshHandle Card { get; }

    internal void Draw(int frame)
    {
        Scenery(frame);
        Breeze(frame);
        Thicket(frame);
        Gusts(frame);
    }

    /// <summary>Everything but the plants.</summary>
    internal void Scenery(int frame)
    {
        _scene.EffectTimeSeconds = .4f + frame * .13f;
        Aim(frame);
        _scene.AddLight(_at + new Vector3(1.3f, 1.3f, -1.6f), new Color(1f, .8f, .5f), 6f, 1.6f, LightShadow.Static(1));
        _scene.AddLight(_at + new Vector3(-1.9f + .1f * frame, 1.4f, -.4f), new Color(.5f, .7f, 1f), 6f, 1.2f, LightShadow.Dynamic);
        _scene.Draw(_floor, Matrix4x4.CreateTranslation(_at + new Vector3(0f, -.1f, 0f)), new Color(.5f, .45f, .35f));
        if (_grounded)
        {
            _scene.Draw(_terrain, Matrix4x4.CreateTranslation(_at + new Vector3(1.5f, .02f, -2.4f)));
            _scene.Draw(_tiles, Matrix4x4.CreateTranslation(_at + new Vector3(-1.6f, .02f, -3.2f)));
        }
        Box(new(.8f, 1.8f, .8f), new(-.6f, .9f, -2.1f), new Color(.8f, .6f, .4f), MotionKey.From(1));
        Box(new(2.6f, .3f, 1.6f), new(1.4f, 1.5f, 1.2f), new Color(.7f, .3f, .25f), MotionKey.From(2));
        for (int i = 0; _decals && i < 4; i++) _scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));

        void Box(Vector3 size, Vector3 centre, Color tint, MotionKey key) => _scene.Draw(new RigidInstanceDraw(_box,
            Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(_at + centre)) { Tint = tint, Motion = key, CutInsideInteriors = true });
    }

    /// <summary>Zooms in steps, so no two frames in a row share a pixel scale.</summary>
    internal void Aim(int frame, float yaw = 0f)
    {
        if (_camera is not null)
        {
            _camera.Position = _at + new Vector3(.3f + .05f * frame, 2.6f, -5.3f);
            _camera.Yaw = yaw + .02f * frame;
            _camera.FieldOfView = 1f + .05f * (frame % 3);
            return;
        }
        _scene.Camera.Frame(_at + new Vector3(.4f + .04f * frame, .5f, -1f), new Vector3(6f, 2f, 5f));
        _scene.Camera.Zoom = 1f + .08f * (frame % 3);
    }

    /// <summary>The meadow in a light wind that stops on small blades, parted by two walkers.</summary>
    internal void Breeze(int frame) => _scene.DrawFoliage(_meadow, _at + new Vector3(.1f * frame, 0f, -2f), new FoliageRenderSettings
    {
        DrawRadius = 7f, DensityRadius = 5f, FadeBandWidth = 2.5f, InstanceFadeBandWidth = .8f, QualityDensity = .95f,
        DistantDensity = .4f, WindDirection = new(1f, .4f), WindStrength = .5f, WindFadeBladePixels = 30f,
    },
    [
        new FoliageInteractor(_at + new Vector3(-.4f + .15f * frame, 0f, -3.1f), 1.3f, .5f + .04f * frame, .5f),
        new FoliageInteractor(_at + new Vector3(1.6f, 0f, -1.8f - .1f * frame), .9f),
    ]);

    /// <summary>A sparse part of the meadow again, nearer and in a faster wind.</summary>
    internal void Gusts(int frame) => _scene.DrawFoliage(_meadow, _at + new Vector3(-.6f, 0f, -3f - .1f * frame), new FoliageRenderSettings
    {
        DrawRadius = 4f, FadeBandWidth = 1.5f, QualityDensity = .5f, DistantDensity = .2f, WindDirection = new(-.3f, 1f),
        WindStrength = .25f, WindSpeed = 3f,
    });

    internal void Thicket(int frame) => _scene.DrawFoliage(_thicket, _at, new FoliageRenderSettings
    {
        DrawRadius = 30f, DistantDensity = 1f, WindStrength = .6f,
    }, [new FoliageInteractor(_at + new Vector3(.8f, 0f, .4f), 3f, 1f, .3f + .06f * frame)]);

    internal void FellTheThicket() => _thicket.Dispose();

    internal void PlantTheThicketAgain() => _thicket = Plant();

    internal void Clear()
    {
        _meadow.Dispose();
        _thicket.Dispose();
    }

    internal void PlantAgain() => (_meadow, _thicket) = (Sow(), Plant());

    FoliageBatch Sow() => _scene.CreateFoliageBatch([.. Enumerable.Range(0, (int)MeadowBytes / 96).Select(plant =>
    {
        float rank = plant * .618034f % 1f;
        return new FoliageInstance(plant % 3 == 0 ? Card : _blade, Grown(plant, .8f + .5f * rank,
            new(-4.4f + .8f * (plant % Row) + .3f * rank, 0f, -7.2f + .8f * (plant / Row) - .25f * rank)), rank,
            CastsShadows: _casts && plant % 3 == 0);
    })], patchSize: 3f);

    FoliageBatch Plant() => _scene.CreateFoliageBatch([.. Enumerable.Range(0, (int)ThicketBytes / 96).Select(plant =>
        new FoliageInstance(plant % 2 == 0 ? _shrub : _glow, Grown(plant, 1f + .06f * plant,
            new(1.9f * MathF.Cos(plant * .63f) + .4f, 0f, 1.3f * MathF.Sin(plant * .63f) - .3f)), plant / 10f, Stiff, _casts))]);

    Matrix4x4 Grown(int plant, float size, Vector3 place) =>
        Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(2.4f * plant) * Matrix4x4.CreateTranslation(_at + place);

    static GltfMesh Painted(GltfMesh mesh, Vector4 colour)
    {
        foreach (ref var vertex in mesh.Vertices.AsSpan()) vertex.Color = colour;
        return mesh;
    }

    // Two crossed quads that stand on their root.
    static GltfMesh Sprig()
    {
        const float half = .32f, height = .7f;
        var vertices = new ModelVertex[8];
        for (int i = 0; i < vertices.Length; i++)
        {
            var across = i < 4 ? Vector3.UnitX : Vector3.UnitZ;
            float u = i % 4 is 1 or 2 ? 1f : 0f, v = i % 4 < 2 ? 1f : 0f;
            vertices[i] = new ModelVertex(across * (u * 2f - 1f) * half + Vector3.UnitY * ((1f - v) * height),
                i < 4 ? -Vector3.UnitZ : Vector3.UnitX, Vector4.One, new Vector2(u, v));
        }
        return new GltfMesh(vertices, new ushort[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 });
    }
}
