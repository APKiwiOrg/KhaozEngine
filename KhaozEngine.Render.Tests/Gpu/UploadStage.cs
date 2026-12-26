using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A mesh of four maps and a pool that arrive over many updates, beside a plain mesh that shares two of the
/// maps. The mesh is drawn from the frame that publishes it until its release.</summary>
internal sealed class UploadStage : IDisposable
{
    internal const int Frames = 14, PlainArrives = 2, DrawnFrames = 3;
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);
    // Neither fits a row of texels, and the second one ends inside a vertex.
    static readonly long[] Allowances = [333, 58, 700];

    readonly Scene3D _scene;
    readonly SceneResourceAccess _access;
    readonly RenderAnchor _anchor = new((long)FarOrigin.X + 1, 0, (long)FarOrigin.Z - 1);
    readonly MeshHandle _floor;
    readonly SceneResourceUpload _model, _pool;
    readonly bool _plainFirst;
    MeshHandle _plain;
    SceneResourceHandle _modelResource, _poolResource;

    internal UploadStage(Scene3D scene, bool plainFirst)
    {
        _scene = scene;
        _access = new(scene);
        _plainFirst = plainFirst;
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Background = BackgroundMode.Solid;
        post.Quality.AntiAliasing = AntiAliasing.Off;
        post.LightDirection = new Vector3(-.5f, -.8f, -.35f);
        scene.RenderOrigin = FarOrigin;
        scene.Camera.Azimuth = .55f;
        _floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
        if (plainFirst) _plain = LoadPlain();
        _model = Begin(ModelData);
        _pool = Begin(PoolData);
    }

    /// <summary>The bytes of every update so far.</summary>
    internal List<long> Updates { get; } = [];
    internal NativeUploadReservation ModelReservation { get; private set; } = null!;
    internal int PublishedAt { get; private set; } = -1;
    internal MeshHandle? Model => _modelResource.Value == 0 ? null : _access.MeshOf(_modelResource);
    internal MeshHandle? Pool => _poolResource.Value == 0 ? null : _access.MeshOf(_poolResource);
    bool Drawn(int frame) => PublishedAt >= 0 && frame < PublishedAt + DrawnFrames;

    internal void Draw(int frame)
    {
        _scene.Camera.Frame(FarOrigin + new Vector3(frame * .04f, .5f, 0f), new Vector3(4.6f, 1.9f, 3.6f));
        _scene.EffectTimeSeconds = frame / 30f;
        if (frame == PlainArrives && !_plainFirst) _plain = LoadPlain();
        if (PublishedAt < 0) Advance(frame);
        else if (frame == PublishedAt + DrawnFrames)
        {
            _scene.ReleaseResource(_modelResource);
            _scene.ReleaseResource(_poolResource);
            _modelResource = _poolResource = default;
        }

        _scene.AddLight(World(1.4f, 2.1f, 1.2f).Translation, new Color(1f, .8f, .5f), 6f, 1.2f, LightShadow.Static(1));
        _scene.Draw(_floor, World(0f, -.35f, 0f), new Color(.45f, .5f, .42f));
        if (_plain.Generation != 0) _scene.Draw(_plain, Matrix4x4.CreateRotationY(.4f) * World(-1.3f, .5f, -.5f), new Color(.8f, .85f, .9f));
        if (!Drawn(frame)) return;

        var here = Matrix4x4.CreateRotationY(.7f) * Matrix4x4.CreateTranslation(0f, .5f, 1.1f);
        _access.DrawResourceAnchored(_modelResource, new RigidInstanceDraw(default, here) { Tint = new Color(.9f, .95f, 1f) }, _anchor);
        _access.DrawResourceAnchored(_modelResource, new RigidInstanceDraw(default, Matrix4x4.CreateScale(.6f)
            * Matrix4x4.CreateTranslation(-2.6f, .4f, 1.7f)) { Dissolve = .4f, DissolveEdgeWidth = .06f, DissolveEdgeColor = Color.White }, _anchor);
        _scene.DrawMeshSilhouette(Model!.Value, Matrix4x4.CreateScale(.5f) * World(2.1f, .3f, 1.4f), new Color(1f, .8f, .1f, .8f), .1f);
        var outline = _scene.BeginMeshOutline(new Color(.2f, .5f, 1f, .9f), 2.5f);
        _scene.DrawMeshOutlineAnchored(outline, Model.Value, here, _anchor, 0f);
        _scene.DrawWater(new WaterSurfaceMesh(Pool!.Value, _anchor, Matrix4x4.CreateTranslation(.4f, -.1f, -1.2f), new WaterLook()));
    }

    // The device is idle before readiness is asked for, so both renderers see the end of a transfer in the same frame.
    void Advance(int frame)
    {
        foreach (var upload in new[] { _model, _pool })
            for (int i = 0; i < Allowances.Length; i++) Updates.Add(upload.Advance(Allowances[(frame + i) % Allowances.Length]));
        _scene.CompleteResourceUploads();
        if (!_model.Ready || !_pool.Ready) return;
        _modelResource = _model.Publish();
        _poolResource = _pool.Publish();
        PublishedAt = frame;
    }

    SceneResourceUpload Begin(SceneUploadData data)
    {
        var reservation = new NativeUploadReservation(_scene.MeasureResourceUpload(data));
        ModelReservation ??= reservation;
        return _scene.PrepareResourceUpload(data, reservation);
    }

    MeshHandle LoadPlain() => _scene.LoadMesh(ModelMesh, new GltfMaterialMaps(Maps.Albedo, Maps.Normal, null, Maps.AlphaCutoff));

    static Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(FarOrigin + new Vector3(x, y, z));

    public void Dispose()
    {
        _model.Dispose();
        _pool.Dispose();
    }

    /// <summary>A box beside its own origin, so a sphere around another centre culls and shadows elsewhere.</summary>
    internal static readonly GltfMesh ModelMesh = MeshOps.WithTangents(Beside(MeshPrimitives.Box()));

    static GltfMesh Beside(GltfMesh box) => new(
        [.. box.Vertices.Select(v => new ModelVertex(v.Position + new Vector3(.3f, .1f, -.2f), v.Normal, v.Color, v.Uv))], box.Indices32);

    internal static readonly GltfMaterialMaps Maps = MapsOf("upload stage");

    /// <summary>The maps under identities of their own, which share no texture with those of another owner.</summary>
    internal static GltfMaterialMaps MapsOf(string owner) => new(
        Image(owner + " bricks", (x, y) => x % 8 < 2 && y % 8 < 3 ? [10, 20, 30, 0] : (y % 4 == 0 ? [90, 80, 70, 255] : [200, 110, 80, 255])),
        Image(owner + " bumps", (x, y) => [(byte)(x % 4 < 2 ? 70 : 186), (byte)(y % 4 < 2 ? 80 : 176), 225, 255]),
        Image(owner + " gloss", (x, _) => [0, (byte)(x % 8 < 4 ? 40 : 230), 0, 255]), .5f,
        Image(owner + " embers", (x, y) => x % 8 < 3 && y % 8 > 4 ? [255, 180, 90, 255] : [0, 0, 0, 255]), new Vector3(2.2f, 1.1f, .3f));

    internal static SceneUploadData ModelData => new(ModelMesh, Maps, null, default);

    internal static readonly byte[] PoolDomain = WaterSurfaceDomain.Encode([new(-1, -1), new(1, -1), new(-1, 1), new(1, -1), new(1, 1), new(-1, 1)]);

    internal static SceneUploadData PoolData => new(MeshPrimitives.Plane(2f, 2f), null, null, PoolDomain);

    static DecodedImage Image(string identity, Func<int, int, byte[]> texel) => new(
        [.. Enumerable.Range(0, 256).SelectMany(i => texel(i % 16, i / 16))], 16, 16, identity);
}
