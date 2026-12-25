using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Models and ground under silhouettes and target outlines of every kind that rigid parts can ask for.</summary>
internal sealed class HighlightStage
{
    internal const int FewHulls = 4, ManyHulls = 7;
    // The first two groups fill the four slots of a first buffer, and the last one has nothing to draw.
    internal const int FewGroups = 2, ManyGroups = 7;
    static readonly (int Parts, int Groups)[] Drawn = [(1, 1), (3, 1), (1, 1), (2, 1), (2, 1), (1, 1), (0, 0)];
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
    static readonly Color[] Rims = [new(.9f, .2f, .15f, 1f), new(.2f, .5f, 1f, .6f), new(1f, .8f, .1f, .8f)];

    readonly Scene3D _scene;
    readonly Vector3 _origin;
    readonly RenderAnchor _anchor;
    readonly bool _combined;
    readonly MeshHandle _floor, _box, _cone, _sheet, _unheld, _terrain, _tiles;
    readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.25f, 1.4f, 12, 8, 4, Axis.Y);
    readonly SkinnedMeshHandle _skin;

    internal HighlightStage(Scene3D scene, string row)
    {
        _scene = scene;
        _combined = row == "combined";
        var post = scene.Post;
        if (row is "resolved" or "upscaled" or "combined")
            NativeRendererResolveTests.Resolving(scene, row == "resolved" ? TemporalUpscale.Native : TemporalUpscale.Performance);
        else
        {
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.Quality.AntiAliasing = row switch
            {
                "msaa" => AntiAliasing.Msaa(4),
                "supersampled" => AntiAliasing.Ssaa(2),
                _ => AntiAliasing.Off,
            };
        }
        if (row is "pixelated" or "fixed")
        {
            post.RenderScale = RenderScale.FixedInternal;
            (post.RenderWidth, post.RenderHeight) = (100, 70);
            post.Pixelated = row == "pixelated";
        }
        scene.ForceTemporalForTests = row == "motion";
        if (row == "debug view") scene.DebugView = SceneDebugView.MotionVectors;
        _origin = row == "origin" ? FarOrigin : Vector3.Zero;
        _anchor = new((long)_origin.X + 1, 0, (long)_origin.Z - 1);
        scene.RenderOrigin = _origin;
        post.BackgroundColor = new Color(.08f, .12f, .2f, 1f);
        post.Hdr.Enabled = row != "ldr";
        post.Bloom.Enabled = post.AmbientOcclusion.Enabled = row is "bloom" or "combined";
        scene.Camera.Azimuth = .55f;
        _floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
        _box = scene.LoadMesh(MeshPrimitives.Box());
        _cone = scene.LoadMesh(MeshPrimitives.Cone(.6f, 1.2f, 7));
        _terrain = scene.LoadMesh(SplatSamples.Chunk(.8f), SplatSamples.LoadSet(scene));
        _tiles = scene.LoadMesh(TileGroundSamples.ReliefPatch(), TileGroundSamples.LoadReliefSet(scene));
        const int texels = AlphaCutoutShadowGpuTests.TexN;
        _sheet = scene.LoadMesh(MeshPrimitives.Plane(1.3f, 1.3f), new Scene3D.SurfaceMaps(
            scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
        _skin = scene.LoadSkinnedMesh(_tube);
        // Native holds no atlas textures yet, so only a part that draws nothing may name one.
        _unheld = scene.LoadMesh(MeshPrimitives.Box(), scene.LoadTexture([255, 255, 255, 255], 1, 1, TextureMipPolicy.AtlasGrid(1, 1)));
    }

    /// <summary>The parts and the groups that the first groups of a frame draw.</summary>
    internal static (int Parts, int Groups) DrawnBy(int groups)
    {
        var (parts, drawn) = (0, 0);
        foreach (var row in Drawn.AsSpan(0, groups)) (parts, drawn) = (parts + row.Parts, drawn + row.Groups);
        return (parts, drawn);
    }

    internal void Draw(int frame, int hulls, int groups)
    {
        _scene.Camera.Frame(_origin + new Vector3(frame * .05f, .5f, 0f), new Vector3(5f, 2f, 5f));
        _scene.EffectTimeSeconds = frame / 30f;
        _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
        for (int i = 0; i < ManyHulls; i++) _scene.Draw(Model(i, frame));
        // Hides one side of the first two targets and of what is drawn around them.
        _scene.Draw(_box, Matrix4x4.CreateScale(.4f, 1.8f, .4f) * World(.9f, .8f, 1.3f), new Color(.1f, .3f, .8f));
        _scene.Draw(_sheet, Sheet, new Color(.6f, .7f, .3f));
        _scene.DrawAnchored(new RigidInstanceDraw(_cone, Anchored(frame))
        { Tint = new Color(.5f, .3f, .6f), Dissolve = .3f, DissolveEdgeWidth = .05f, DissolveEdgeColor = Color.White }, _anchor);
        if (_combined)
        {
            _scene.DrawSkinned(new SkinnedInstanceDraw(_skin, World(-1.9f, 0f, 1.4f)) { Motion = MotionKey.From(40) },
                MotionTestScene.Bent(_tube, .1f * frame));
            _scene.DrawWater(new WaterPlane(1.8f, .12f, 1.6f, .9f, look: new WaterLook()));
            for (int i = 0; i < 4; i++) _scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));
        }
        DrawHighlights(frame, hulls, groups);
        _scene.DebugLine(World(-2f, .8f, 0f).Translation, World(2f, .4f, .6f).Translation, Color.White);
    }

    /// <summary>Queues hulls of two widths, of which each second one lies over the one before, and the first groups.
    /// Every frame ends with another group, whose masks stay readable.</summary>
    internal void DrawHighlights(int frame, int hulls, int groups)
    {
        for (int i = 0; i < hulls; i++)
            _scene.DrawMeshSilhouette(Mesh(i), Placement(i, frame), Rims[i % Rims.Length], i % 2 == 0 ? .05f : .16f);
        for (int i = 0; i < groups; i++) DrawGroup((i + frame) % groups, frame);
    }

    void DrawGroup(int kind, int frame)
    {
        switch (kind)
        {
            case 0:
                _scene.DrawMeshOutline(Mesh(0), Placement(0, frame), Rims[0], .5f);
                break;
            case 1:
                var union = _scene.BeginMeshOutline(Rims[2], 2.5f);
                for (int i = 1; i < 4; i++) _scene.DrawMeshOutline(union, Mesh(i), Placement(i, frame));
                break;
            case 2:
                _scene.DrawMeshOutline(Mesh(1), Placement(1, frame), Rims[1], 8f, MeshOutlineOcclusion.None);
                break;
            case 3:
                var masked = _scene.BeginMeshOutline(new Color(.9f, .3f, 1f, 1f), 1.5f);
                _scene.DrawMeshOutline(masked, _sheet, Sheet);
                _scene.DrawMeshOutline(masked, Mesh(4), Placement(4, frame));
                break;
            case 4:
                var eroding = _scene.BeginMeshOutline(Rims[0], 2f);
                _scene.DrawMeshOutlineDissolved(eroding, Mesh(5), Placement(5, frame), .45f, dissolveComplement: false);
                _scene.DrawMeshOutlineDissolved(eroding, Mesh(6), Placement(6, frame), .45f, dissolveComplement: true);
                break;
            case 5:
                var anchored = _scene.BeginMeshOutline(new Color(.2f, 1f, .9f, .9f), 3f);
                _scene.DrawMeshOutlineAnchored(anchored, _cone, Anchored(frame), _anchor, .3f);
                break;
            default:
                _scene.BeginMeshOutline(Rims[0], 4f);
                var gone = _scene.BeginMeshOutline(Rims[1], 4f);
                _scene.DrawMeshOutlineDissolved(gone, _box, Placement(0, frame), 1f, dissolveComplement: false);
                _scene.DrawMeshOutlineDissolved(gone, _unheld, Placement(0, frame), 0f, dissolveComplement: true);
                _scene.DrawSkinnedOutlineDissolved(gone, _skin, _tube.RestPose, World(0f, 0f, 0f), 1f, dissolveComplement: false);
                break;
        }
    }

    /// <summary>Queues an outline that holds a live skin.</summary>
    internal void DrawSkinnedOutline() =>
        _scene.DrawSkinnedOutline(_skin, _tube.RestPose, World(0f, 0f, 1f), Rims[0], 2f);

    /// <summary>Queues highlights of meshes that are gone before the frame is prepared, and returns the places of the hulls.</summary>
    internal int[] DrawUnloaded(int frame, bool besideLiveParts)
    {
        int first = _scene.SilhouetteDrawCount;
        var mesh = _scene.LoadMesh(MeshPrimitives.Box(.7f));
        var skin = _scene.LoadSkinnedMesh(_tube);
        for (int i = 0; i < 2; i++) _scene.DrawMeshSilhouette(mesh, World(i, 1.5f, 0f), Rims[i], .1f);
        _scene.DrawMeshOutline(mesh, World(0f, 1.5f, 0f), Rims[0], 2f);
        var mixed = _scene.BeginMeshOutline(Rims[2], 3f);
        _scene.DrawMeshOutline(mixed, mesh, World(1f, 1.5f, 0f));
        _scene.DrawSkinnedOutline(mixed, skin, _tube.RestPose, World(1f, 0f, 0f));
        if (besideLiveParts) _scene.DrawMeshOutline(mixed, Mesh(2), Placement(2, frame));
        _scene.UnloadMesh(mesh);
        _scene.UnloadSkinnedMesh(skin);
        return [first, first + 1];
    }

    RigidInstanceDraw Model(int index, int frame)
    {
        var model = new RigidInstanceDraw(Mesh(index), Placement(index, frame))
        {
            Tint = new Color(.3f + index % 3 * .2f, .4f, .6f - index % 4 * .1f), Motion = MotionKey.From((ulong)index + 1),
        };
        return index is 3 or 5 or 6 ? model with
        {
            Dissolve = .45f, DissolveEdgeWidth = .08f, DissolveEdgeColor = Color.White, DissolveComplement = index == 6 ? 1f : 0f,
        } : model;
    }

    /// <summary>Splat terrain and tile ground stand among the solids, in the first groups and the hulls of every view.</summary>
    internal MeshHandle Mesh(int index) => index switch { 1 => _terrain, 2 => _tiles, 5 => _cone, _ => _box };

    internal Matrix4x4 Placement(int index, int frame) => Matrix4x4.CreateScale((index is 1 or 2 ? .4f : .7f) + index % 3 * .15f)
        * Matrix4x4.CreateRotationY(.4f * index + .06f * frame)
        * World((index / 2 - 1.2f) * 1.3f + index % 2 * .55f, .5f + .04f * frame, .5f - index % 2 * .6f);

    Matrix4x4 Sheet => Matrix4x4.CreateRotationX(MathF.PI / 2f) * World(-.9f, .8f, 1.7f);

    static Matrix4x4 Anchored(int frame) => Matrix4x4.CreateTranslation(.3f + frame * .03f, .1f, 2.2f);

    internal Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));
}
