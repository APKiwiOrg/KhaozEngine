using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Bodies that move, dissolve, leave and come back among lamps, water, decals and highlights, 73 km from the origin.</summary>
internal sealed class CharacterStage
{
    internal const int Fading = 4, Faded = 12, Returned = 20, Shown = 15, Crowded = 18, Crowd = 6;
    static readonly Vector3 Site = new(65536f, 0f, -32768f);
    static readonly Color Edge = new(.1f, 1f, .2f, 1f);

    readonly Scene3D _scene;
    readonly MeshHandle _floor, _box, _cone;
    // 384 vertices each, so the crowd outgrows what the bodies before it needed in either skinning arm.
    readonly SkinnedGltfMesh _body = SkinnedMeshBuilder.BuildTube(.25f, 1.5f, 23, 16, 4, Axis.Y);
    readonly SkinnedMeshHandle _plain, _masked;
    readonly WaterLook _pool = new() { WaterColumnLight = true, SwellAmplitude = 0f };

    internal CharacterStage(Scene3D scene, bool resolves)
    {
        _scene = scene;
        NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Quality);
        var post = scene.Post;
        if (!resolves) post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
        post.Hdr.Enabled = post.Bloom.Enabled = true;
        post.LightDirection = new Vector3(-.5f, -.8f, -.3f);
        post.Quality.Shadows.BlobOpacity = .5f;
        scene.RenderOrigin = Site;
        scene.Camera.Azimuth = .55f;
        _floor = scene.LoadMesh(MeshPrimitives.Tile(60f, .1f));
        _box = scene.LoadMesh(MeshPrimitives.Box());
        _cone = scene.LoadMesh(MeshPrimitives.Cone(.4f, .9f, 7));
        _plain = scene.LoadSkinnedMesh(_body);
        const int texels = AlphaCutoutShadowGpuTests.TexN;
        _masked = scene.LoadSkinnedMesh(_body, new Scene3D.SurfaceMaps(
            scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
    }

    /// <summary>The skins a frame submits, and those among them that only cast.</summary>
    internal static (int Submitted, int ShadowOnly) SkinsOf(int frame) =>
        (5 + (frame is < Faded or >= Returned ? 1 : 0) + (frame >= Fading ? 1 : 0) + (frame >= Crowded ? Crowd : 0), frame < Shown ? 1 : 0);

    internal void Draw(int frame)
    {
        _scene.Camera.Frame(Site + new Vector3(frame * .04f, .5f, 0f), new Vector3(6f, 2f, 6f));
        _scene.EffectTimeSeconds = frame / 30f;
        _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
        _scene.AddLight(World(1.6f, 1.9f, -1.2f).Translation, new Color(1f, .8f, .5f), 5f, 1.4f, LightShadow.Static(1));
        _scene.AddLight(World(-1.5f + frame * .05f, 2.2f, 1.2f).Translation, new Color(.5f, .7f, 1f), 5f, 1f, LightShadow.Dynamic);
        _scene.Draw(new RigidInstanceDraw(_box, Matrix4x4.CreateScale(.5f, .9f, .5f) * World(1f + .04f * frame, .45f, -1.9f))
        { Tint = new Color(.7f, .3f, .25f), Motion = MotionKey.From(20), ShadowMobility = ShadowCasterMobility.Dynamic });
        _scene.Draw(_box, Hull, new Color(.3f, .35f, .8f));
        _scene.Draw(_cone, Cone, new Color(.8f, .7f, .2f));
        for (int i = 0; i < 4; i++)
        {
            var decal = NativeRendererDecalTests.Decal(i, frame);
            _scene.DrawGroundDecal(decal with { Center = decal.Center + Site });
        }
        var pool = World(1.9f, .8f, 1.7f).Translation;
        _scene.DrawWater(new WaterPlane(pool.X, pool.Y, pool.Z, 1.1f, look: _pool, floorY: 0f));
        DrawBodies(frame);
        DrawHighlights(frame);
    }

    static Matrix4x4 Hull => Matrix4x4.CreateScale(.7f) * World(-2.4f, .35f, -.9f);
    static Matrix4x4 Cone => World(-1.4f, .45f, 1.9f);
    static Matrix4x4 Walk(int frame) => Matrix4x4.CreateRotationY(.1f * frame) * World(-1.2f + .08f * frame, 0f, .4f);
    static Matrix4x4 Fade(int frame) => World(.2f, 0f, -.9f + .03f * frame);
    static float Dissolved(int frame) => Math.Clamp((frame - Fading) / (float)(Faded - Fading), 0f, 1f);

    void DrawBodies(int frame)
    {
        Body(1, Walk(frame), frame);
        // One body takes over from another through a dissolve and its complement, and the first one returns later.
        var fading = new SkinnedInstanceDraw(_plain, Fade(frame)) { DissolveEdgeWidth = .06f, DissolveEdgeColor = Edge };
        if (frame < Faded) Body(2, Fade(frame), frame, fading with { Dissolve = Dissolved(frame) });
        if (frame >= Returned) Body(2, Fade(frame), frame);
        if (frame >= Fading)
            Body(3, Fade(frame), frame, fading with { Dissolve = frame < Faded ? Dissolved(frame) : 0f, DissolveComplement = frame < Faded ? 1f : 0f });
        Body(4, World(1.4f, 0f, -.4f), frame, new SkinnedInstanceDraw(_plain, default) { ShadowOnly = frame < Shown });
        // Stands on the floor of the pool with the surface above it.
        Body(5, Matrix4x4.CreateScale(.45f) * World(1.7f + .02f * frame, 0f, 1.6f), frame);
        Body(6, World(-.4f, 0f, 1.7f), frame, new SkinnedInstanceDraw(_masked, default));
        Body(0, World(-2.1f, 0f, .7f), 0);
        for (int i = 0; frame >= Crowded && i < Crowd; i++)
            Body((ulong)i + 30, World(-2.5f + i, 0f, -2.4f + .05f * frame), frame + i);
    }

    void Body(ulong key, Matrix4x4 world, int bend, SkinnedInstanceDraw? body = null)
    {
        _scene.DrawSkinned((body ?? new SkinnedInstanceDraw(_plain, world)) with
        {
            Model = world, Motion = key == 0 ? MotionKey.None : MotionKey.From(key),
            Tint = new Color(.3f + key % 3 * .25f, .75f - key % 4 * .12f, .35f + key % 2 * .3f),
        }, Pose(key, bend));
        // Drawn only by the frames whose shadows are blobs.
        _scene.AddShadowBlob(new ShadowBlob(world.Translation, 0f, .5f));
    }

    Matrix4x4[] Pose(ulong key, int bend) => MotionTestScene.Bent(_body, .06f * key + .05f * bend);

    // The two groups change places on every frame, because only the masks of the last one can be read back.
    void DrawHighlights(int frame)
    {
        _scene.DrawMeshSilhouette(_box, Hull, new Color(1f, .8f, .1f, .8f), .06f);
        if (frame % 2 == 0) OutlineScenery();
        OutlineBodies();
        if (frame % 2 != 0) OutlineScenery();

        void OutlineScenery()
        {
            var group = _scene.BeginMeshOutline(new Color(.2f, .5f, 1f, .9f), 2f);
            _scene.DrawMeshOutline(group, _cone, Cone);
            _scene.DrawMeshOutline(group, _box, Hull);
        }

        void OutlineBodies()
        {
            var group = _scene.BeginMeshOutline(new Color(1f, .3f, .2f), 1.5f);
            _scene.DrawSkinnedOutline(group, _plain, Pose(1, frame), Walk(frame));
            if (frame < Faded) _scene.DrawSkinnedOutlineDissolved(group, _plain, Pose(2, frame), Fade(frame), Dissolved(frame), dissolveComplement: false);
        }
    }

    static Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(Site + new Vector3(x, y, z));
}
