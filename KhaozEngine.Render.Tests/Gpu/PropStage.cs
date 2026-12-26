using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Props of four parts that meet at their borders and share no material, under every way a caller draws them.</summary>
internal sealed class PropStage
{
    internal const int PartCount = 4, Frames = 6;
    const int Crowd = 8, Unloaded = 3;
    /// <summary>The rigid instances a frame queues, all of them in view.</summary>
    internal const int Instances = 1 + PartCount * (5 + Crowd);
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
    static readonly Color Edge = new(.1f, 1f, .2f, 1f);

    readonly Scene3D _scene;
    readonly Vector3 _origin;
    readonly bool _decals;
    readonly MeshHandle _floor;
    readonly Scene3D.PropHandle _prop;
    readonly IReadOnlyList<MeshHandle> _parts;
    Scene3D.PropHandle _visitor;

    internal PropStage(Scene3D scene, string row)
    {
        _scene = scene;
        _decals = row == "combined";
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
        post.AmbientOcclusion.Enabled = row == "combined";
        post.LightDirection = new Vector3(-.5f, -.8f, -.35f);
        scene.RenderOrigin = _origin = row == "origin" ? FarOrigin : Vector3.Zero;
        scene.Camera.Azimuth = .55f;
        _floor = scene.LoadMesh(MeshPrimitives.Tile(60f, .1f));
        _prop = scene.LoadProp(Parts());
        _parts = scene.LoadPropMeshes(Parts());
        _visitor = scene.LoadProp(Parts());
    }

    internal void Draw(int frame)
    {
        _scene.Camera.Frame(_origin + new Vector3(frame * .05f, .6f, -.4f), new Vector3(5.2f, 1.8f, 3.4f));
        _scene.EffectTimeSeconds = frame / 30f;
        _scene.AddLight(World(1.4f, 2.2f, 1.1f).Translation, new Color(1f, .8f, .5f), 6f, 1.4f, LightShadow.Static(1));
        _scene.AddLight(World(-1.6f + frame * .06f, 2.4f, .9f).Translation, new Color(.5f, .7f, 1f), 6f, 1f, LightShadow.Dynamic);
        _scene.Draw(_floor, World(0f, -.05f, 0f), new Color(.45f, .5f, .42f));
        _scene.Draw(_prop, Whole(frame), new Color(.9f, .85f, .8f));
        for (int i = 0; i < _parts.Count; i++)
            _scene.Draw(new RigidInstanceDraw(_parts[i], ByParts(frame)) { Material = Material.Shiny(1f, 8f), Motion = MotionKey.From((ulong)i + 1) });
        for (int i = 0; i < Crowd; i++)
            _scene.Draw(_prop, Matrix4x4.CreateScale(.5f) * Matrix4x4.CreateRotationY(.5f * i)
                * World(-3.1f + .85f * i, 0f, -1.9f - .1f * (i % 2)), new Color(.5f + .06f * i, .8f, .9f - .05f * i));
        foreach (var part in _parts)
        {
            var draw = new RigidInstanceDraw(part, Fading) { Dissolve = .45f, DissolveEdgeWidth = .06f, DissolveEdgeColor = Edge };
            _scene.Draw(draw);
            _scene.Draw(draw with { Tint = new Color(.3f, .5f, .9f), DissolveComplement = 1f });
        }
        DrawVisitor(frame);
        DrawHighlights(frame);
        for (int i = 0; _decals && i < 4; i++) _scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));
    }

    // The visitor leaves after its draws are queued. Freed slots come back last first, so the parts of the next prop
    // land in each other's slots.
    void DrawVisitor(int frame)
    {
        if (frame == Unloaded + 1) _visitor = _scene.LoadProp(Parts());
        _scene.Draw(_visitor, Matrix4x4.CreateRotationY(.8f) * World(2.7f, 0f, .2f), new Color(.8f, .7f, .95f));
        if (frame == Unloaded) _scene.UnloadProp(_visitor);
    }

    // The two groups change places on every frame, because only the masks of the last one can be read back.
    void DrawHighlights(int frame)
    {
        foreach (var part in _prop.Parts) _scene.DrawMeshSilhouette(part, Whole(frame), new Color(1f, .8f, .1f, .8f), .14f);
        if (frame % 2 == 0) OutlineFading();
        var plain = _scene.BeginMeshOutline(new Color(.2f, .5f, 1f, .9f), 2.5f);
        foreach (var part in _parts) _scene.DrawMeshOutline(plain, part, ByParts(frame));
        if (frame % 2 != 0) OutlineFading();

        void OutlineFading()
        {
            var fading = _scene.BeginMeshOutline(new Color(1f, .3f, .2f), 1.5f);
            foreach (var part in _parts) _scene.DrawMeshOutlineDissolved(fading, part, Fading, .45f, dissolveComplement: false);
        }
    }

    static Matrix4x4 Spin(int frame) => Matrix4x4.CreateRotationY(.3f + .07f * frame);
    Matrix4x4 Whole(int frame) => Spin(frame) * World(-.9f, 0f, .4f);
    Matrix4x4 ByParts(int frame) => Spin(-frame) * World(.95f + .04f * frame, 0f, .5f);
    Matrix4x4 Fading => World(-2.6f, 0f, .6f);
    Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));

    /// <summary>A plinth without maps, walls with 32-bit indices, a glowing roof and masked vanes, each on the borders of the last.</summary>
    internal static IReadOnlyList<GltfMeshPart> Parts()
    {
        var (foot, sill, eaves) = (Ring(.75f, 0f), Ring(.5f, .2f), Ring(.5f, 1.1f));
        var apex = new Vector3(0f, 1.7f, 0f);
        return
        [
            new(Faces(0, Sides(foot, sill)), default),
            new(Faces(1 << 16, Sides(sill, eaves)), new GltfMaterialMaps(
                Image("walls", (x, y) => (y % 4 == 0 || (x + y / 4 * 4) % 8 == 0) ? [90, 80, 70, 255] : [200, 110, 80, 255]),
                Image("bumps", (x, y) => [(byte)(x % 4 < 2 ? 70 : 186), (byte)(y % 4 < 2 ? 80 : 176), 225, 255]),
                Image("gloss", (x, _) => [0, (byte)(x % 8 < 4 ? 40 : 230), 0, 255]))),
            new(Faces(0, [.. Enumerable.Range(0, 4).Select(i => new[] { eaves[i], eaves[(i + 1) % 4], apex })]), new GltfMaterialMaps(
                Image("tiles", (_, y) => y % 4 < 2 ? [60, 70, 120, 255] : [120, 130, 170, 255]), null, null, 0f,
                Image("windows", (x, y) => x % 8 < 3 && y % 8 < 3 ? [255, 255, 255, 255] : [0, 0, 0, 255]), new Vector3(2.2f, 1.1f, .3f))),
            new(Faces(0, Vane(sill[1], eaves[1]), Vane(sill[3], eaves[3])), new GltfMaterialMaps(
                Image("vanes", (x, y) => x is > 4 and < 11 && y is > 3 and < 13 ? [40, 200, 90, 0] : [60, 210, 100, 255]), null, null, .5f)),
        ];

        static Vector3[][] Sides(Vector3[] lower, Vector3[] upper) =>
            [.. Enumerable.Range(0, 4).Select(i => new[] { lower[i], lower[(i + 1) % 4], upper[(i + 1) % 4], upper[i] })];

        static Vector3[] Vane(Vector3 low, Vector3 high)
        {
            var reach = low with { Y = 0f };
            return [low, low + reach, high + reach, high];
        }
    }

    static Vector3[] Ring(float half, float y) => [new(-half, y, half), new(half, y, half), new(half, y, -half), new(-half, y, -half)];

    // Vertices that no triangle names push the indices of the others past 16 bits.
    static GltfMesh Faces(int unnamed, params Vector3[][] faces)
    {
        var vertices = new List<ModelVertex>(Enumerable.Repeat(new ModelVertex(faces[0][0], Vector3.Zero, Vector4.Zero), unnamed));
        var indices = new List<uint>();
        foreach (var face in faces)
        {
            var normal = Vector3.Normalize(Vector3.Cross(face[1] - face[0], face[2] - face[0]));
            uint first = (uint)vertices.Count;
            for (int i = 0; i < face.Length; i++)
                vertices.Add(new ModelVertex(face[i], normal, Vector4.One, new Vector2(i is 1 or 2 ? 1f : 0f, i < 2 ? 1f : 0f)));
            for (uint i = 2; i < face.Length; i++) indices.AddRange([first, first + i - 1, first + i]);
        }
        return MeshOps.WithTangents(new GltfMesh(vertices.ToArray(), indices.ToArray()));
    }

    static DecodedImage Image(string identity, Func<int, int, byte[]> texel) => new(
        [.. Enumerable.Range(0, 256).SelectMany(i => texel(i % 16, i / 16))], 16, 16, "prop stage " + identity);
}
