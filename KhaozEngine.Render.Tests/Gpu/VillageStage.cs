using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Ground, plants, water, props, a figure and effects in one view, with a moving camera, a resize and a dropped view.</summary>
internal sealed class VillageStage
{
    internal const int Width = 176, Height = 120, Frames = 6;
    internal const int DroppedFrame = 2, ResizedFrame = 3;

    readonly Scene3D _scene;
    readonly FoliageStage _plants;
    InteriorHeightField Rooms { get; }
    readonly MeshHandle _floor, _box, _hill, _lane, _cut, _raised, _overlay;
    readonly IReadOnlyList<MeshHandle> _prop;
    readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.25f, 1.4f, 12, 8, 4, Axis.Y);
    readonly SkinnedMeshHandle _figure;
    readonly Scene3D.TextureHandle _sprite, _atlas;
    readonly WaterLook _pool, _pond, _sea;

    /// <summary>Both scenes of a pair take the same <paramref name="rooms"/>, whose key crosses in the packet.</summary>
    internal VillageStage(Scene3D scene, string route, InteriorHeightField rooms)
    {
        _scene = scene;
        _plants = new FoliageStage(scene, "orthographic", casts: true);
        var post = scene.Post;
        if (route == "temporal") NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Quality);
        else
        {
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
        }
        post.Hdr.Enabled = post.Bloom.Enabled = true;
        post.AmbientOcclusion.Enabled = route == "temporal";
        post.Background = BackgroundMode.Solid;
        post.BackgroundColor = new Color(.09f, .13f, .2f, 1f);
        post.LightDirection = new Vector3(-.45f, -.8f, -.35f);
        var water = post.Water;
        water.GridMode = WaterGridMode.Clipmap;
        water.UnderwaterSunlight = true;
        water.SeaState = new WaterSeaState
        {
            WindSpeed = 5f, WindDirectionDegrees = 40f, FetchKilometres = .6f, SwellDirectionDegrees = 75f, Choppiness = 1.2f, Seed = 3,
            CascadeCount = 3, CascadeTileMetres = 14f, CascadeTileRatio = 3.3f, CascadeResolution = 64,
        };
        _pool = new WaterLook { WaveSource = WaterWaveSource.Procedural, UnderwaterCaustics = true, SwellAmplitude = 0f, Clarity = .9f };
        _pond = new WaterLook { WaveSource = WaterWaveSource.Procedural, SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), Opacity = .85f };
        _sea = new WaterLook { WaveSource = WaterWaveSource.FftOcean, DeepColor = new Color(.04f, .2f, .3f, 1f), Opacity = .9f };
        Rooms = rooms;

        _floor = scene.LoadMesh(MeshPrimitives.Tile(24f, .1f));
        _box = scene.LoadMesh(MeshPrimitives.Box());
        _hill = scene.LoadMesh(SplatSamples.Chunk(.8f), SplatSamples.LoadSet(scene));
        _lane = scene.LoadMesh(TileGroundSamples.ReliefPatch(), TileGroundSamples.LoadReliefSet(scene));
        (_cut, _raised) = BoundedWaterMeshes.Load(scene);
        _overlay = scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.2f, .65f, .95f, .55f), wide: false));
        _prop = scene.LoadPropMeshes(PropStage.Parts());
        _figure = scene.LoadSkinnedMesh(_tube);
        _sprite = scene.LoadTexture([200, 50, 190, 230], 1, 1, TextureMipPolicy.None);
        _atlas = scene.LoadTexture(NativeRendererTextureEffectsTests.SheetPixels(), 128, 128, TextureMipPolicy.AtlasGrid(4, 4));
    }

    internal void Draw(int frame)
    {
        if (frame == ResizedFrame) (_scene.Post.MaxRenderWidth, _scene.Post.MaxRenderHeight) = (112, 76);
        if (frame == DroppedFrame)
        {
            Queue(frame, turn: .5f);
            _scene.PrepareFrame(Width, Height);
            _scene.Begin();
        }
        Queue(frame, turn: 0f);
    }

    void Queue(int frame, float turn)
    {
        // An even step keeps the managed ocean at the time of the frame.
        _scene.EffectTimeSeconds = .4f + frame / 64f;
        _scene.InteriorCut = Rooms;
        _scene.Camera.Azimuth = .6f + turn + .04f * frame;
        _scene.Camera.Frame(new Vector3(.1f * frame, .5f, 0f), new Vector3(10f, 4f, 10f));
        _scene.AddLight(new Vector3(1.3f, 1.5f, .1f), new Color(1f, .8f, .5f), 6f, 1.6f, LightShadow.Static(1));
        _scene.AddLight(new Vector3(-1.9f + .1f * frame, 1.7f, 1.4f), new Color(.5f, .7f, 1f), 6f, 1.2f, LightShadow.Dynamic);

        _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.1f, 0f), new Color(.45f, .5f, .42f));
        _scene.Draw(_hill, Matrix4x4.CreateTranslation(-4.5f, .02f, -3.5f));
        _scene.Draw(_lane, Matrix4x4.CreateTranslation(-1f, .02f, -5f));
        _plants.Breeze(frame);
        _plants.Thicket(frame);
        _plants.Gusts(frame);

        House();
        Props();
        Figure(frame);
        for (int i = 0; i < 4; i++) _scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));

        _scene.DrawWater(new WaterPlane(-3.3f, .3f, 2.8f, 1.4f, 1.4f, _pool, floorY: -.05f));
        _scene.DrawWater(new WaterSurfaceMesh(_cut, default, Matrix4x4.CreateRotationY(.3f + .04f * frame) * Matrix4x4.CreateTranslation(3.4f, .15f, 2.8f), _pond));
        _scene.DrawWater(new WaterSurfaceMesh(_raised, default, Matrix4x4.CreateTranslation(3.8f, .1f, -2.8f), _pond));
        _scene.DrawWater(new WaterPlane(-8.5f, .05f, 5.5f, 4f, 4f, _sea));

        Effects(frame);
    }

    void House()
    {
        Block(new(.2f, 1.8f, 3f), new(3f, .9f, -.5f), new Color(.75f, .55f, .5f));
        Block(new(3f, 1.8f, .2f), new(1.5f, .9f, -2.2f), new Color(.8f, .6f, .4f));
        // The roof lies within the rooms, so the cut takes it away and shows the table.
        Block(new(3f, .25f, 3.2f), new(1.4f, 1.75f, -.5f), new Color(.7f, .3f, .25f));
        _scene.Draw(new RigidInstanceDraw(_box, World(new(.7f, .6f, .7f), new(1.2f, .3f, -.5f))) { Tint = new Color(.9f, .85f, .8f) });

        void Block(Vector3 size, Vector3 centre, Color tint) =>
            _scene.Draw(new RigidInstanceDraw(_box, World(size, centre)) { Tint = tint, CutInsideInteriors = true });
    }

    void Props()
    {
        foreach (var part in _prop)
        {
            var draw = new RigidInstanceDraw(part, World(new(.8f), new(3.2f, 0f, .6f))) { Dissolve = .45f, DissolveEdgeWidth = .06f, DissolveEdgeColor = Color.White };
            _scene.Draw(draw);
            _scene.Draw(draw with { Tint = new Color(.3f, .5f, .9f), DissolveComplement = 1f });
        }
    }

    // The wall hides part of the box. The silhouette hull is depth tested, so only its rim beside the wall is drawn.
    void Figure(int frame)
    {
        var at = Matrix4x4.CreateTranslation(-1.6f + .08f * frame, 0f, 1.2f);
        var pose = MotionTestScene.Bent(_tube, .2f + .06f * frame);
        _scene.DrawSkinned(new SkinnedInstanceDraw(_figure, at) { Tint = new Color(.8f, .6f, .3f), Motion = MotionKey.From(40) }, pose);
        var outline = _scene.BeginMeshOutline(new Color(1f, .3f, .2f), 1.5f);
        _scene.DrawSkinnedOutline(outline, _figure, pose, at);
        _scene.Draw(_box, World(new(1.4f, 1.6f, .25f), new(.7f, .8f, 2.4f)), new Color(.4f, .45f, .6f));
        var hidden = World(new(.6f), new(.8f, .4f, 1.4f));
        _scene.Draw(_box, hidden, new Color(.2f, .7f, .8f));
        _scene.DrawMeshSilhouette(_box, hidden, new Color(1f, .9f, .1f), .06f);
    }

    void Effects(int frame)
    {
        var centre = new Vector3(.4f, .8f, 1.4f);
        NativeRendererParticleTests.DrawShapes(_scene, new Vector3(-.4f, .2f, 0f), 12);
        _scene.DrawParticle(new ParticleSprite
        {
            Position = centre, Size = .5f, Color = new Color(.8f, .85f, 1f, .75f),
            Flipbook = new ParticleFlipbook(_atlas, 4, 4, default, 0f, true), FlipbookFrame = frame * 3.25f,
        });
        NativeRendererVertexEffectsTests.DrawVertexEffects(_scene, Vector3.Zero);
        _scene.DrawBillboard(_sprite, new Vector3(-2.4f, .8f, .4f), .55f, Color.White);
        _scene.DrawOverlayMesh(_overlay, Matrix4x4.CreateTranslation(.9f + .03f * frame, .5f, .8f));
        _scene.DrawDistortion(new DistortionSprite { Position = new Vector3(-3.3f, .7f, 2.8f), Size = .7f, Strength = .4f });
        _scene.DebugLine(new Vector3(-2f, .9f, .4f), new Vector3(2f, .4f, .9f), Color.White);
    }

    static Matrix4x4 World(Vector3 size, Vector3 centre) => Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(centre);
}
