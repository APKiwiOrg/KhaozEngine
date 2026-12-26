using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The parts of a map, 73 km out, that arrive in small updates and are drawn from the frame that publishes each of them. Two fields of
/// plants stand at an anchor each and wait for one of their meshes, and a plain batch stands between them.</summary>
internal sealed class MapUploadStage : IDisposable
{
    internal const int Width = 208, Height = 144, DrawnFrames = 7;
    /// <summary>The origin moves this many frames after the last publication.</summary>
    internal const int OriginMoves = 2;
    const int MeshUploads = 3;
    // Neither divides a row, a level or an instance, and the last one ends inside a vertex.
    static readonly long[] Allowances = [1337, 298, 710];
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);

    readonly Scene3D _scene;
    readonly SceneResourceAccess _access;
    readonly RenderAnchor _anchor = new((long)FarOrigin.X + 3, 1, (long)FarOrigin.Z - 2);
    readonly RenderAnchor _hedgeAnchor = new((long)FarOrigin.X - 2, 2, (long)FarOrigin.Z + 1);
    readonly MeshHandle _floor, _bush;
    readonly FoliageBatch _weeds;
    readonly List<Upload> _uploads = [];

    internal sealed record Upload(string Name, SceneResourceUpload Work, NativeUploadReservation Reservation)
    {
        internal SceneResourceHandle Resource { get; set; }
        internal int PublishedAt { get; set; } = -1;
        internal bool Drawn => Resource.Value != 0;
    }

    internal MapUploadStage(Scene3D scene, string row)
    {
        _scene = scene;
        _access = new(scene);
        var post = scene.Post;
        if (row == "combined") NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Performance);
        else
        {
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Background = BackgroundMode.Solid;
            post.Quality.AntiAliasing = AntiAliasing.Off;
        }
        post.AmbientOcclusion.Enabled = row == "combined";
        post.LightDirection = new Vector3(-.5f, -.8f, -.35f);
        scene.RenderOrigin = FarOrigin;
        scene.Camera.Azimuth = .55f;
        _floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
        _bush = scene.LoadMesh(MeshPrimitives.Cone(.24f, .55f, 7));
        _weeds = scene.CreateFoliageBatch([.. Enumerable.Range(0, 12).Select(plant => new FoliageInstance(_bush,
            World(-2.4f + .45f * plant, -.2f, .9f + .3f * (plant % 3)), plant / 12f, Stiff, plant % 2 == 0))]);
        Begin("ground", Ground);
        Begin("part", UploadStage.ModelData);
        Begin("pool", UploadStage.PoolData);
    }

    /// <summary>Of an odd shape, so that a level in the place of another one shows.</summary>
    internal const int Across = 20, Down = 12;
    static readonly FoliageMotionProfile Stiff = new(.3f, .15f, .4f, .035f);

    internal static SceneUploadData Ground { get; } = new(TileGroundSamples.Patch(new(0, 1, 2, 3), overlay: 2, rise: .3f), null, null, default,
        new SceneGroundMaterialData(Across, Down, Layers(), .3f, new TerrainSamplerConfig(GpuSamplerFilter.MinLinearMagLinearMipLinear, 1, 0)));

    static TileGroundLayerImage[] Layers()
    {
        var noise = new Random(11);
        return [.. TileGroundSamples.PlainLayers(new Color(1f, .9f, .8f)).Select(layer =>
        {
            byte[] texels = new byte[Across * Down * 4];
            noise.NextBytes(texels);
            return new TileGroundLayerImage { AlbedoRgba = texels, Tint = layer.Tint, TilesPerMetre = layer.TilesPerMetre, Steep = layer.Steep };
        })];
    }

    /// <summary>A kind that casts beside two that do not, one of them in two parts, on the meshes that the scene gives them.</summary>
    internal static SceneUploadData Plants(MeshHandle bush, MeshHandle card, RenderAnchor anchor)
    {
        const int plants = 36, row = 9;
        return new(null, null, new SceneFoliageSource(anchor, Enumerable.Range(0, plants).Select(plant => Matrix4x4.CreateScale(.9f + .4f * Rank(plant)) * Matrix4x4.CreateRotationY(2.4f * plant)
                * Matrix4x4.CreateTranslation(-3.9f + .85f * (plant % row) + .3f * Rank(plant), -1.2f, .4f + 1.1f * (plant / row))).ToArray(),
            Enumerable.Range(0, plants).Select(Rank).ToArray(), Enumerable.Range(0, plants).Select(plant => plant % 3).ToArray(),
            // On Vulkan managed refuses a solid anchored caster behind any cut out one, so only the cards cast.
            [new("bush", [bush], Stiff, false), new("tuft", [bush, card], FoliageMotionProfile.Blade, false), new("card", [card], Stiff, true)],
            SceneFoliageTransformSpace.AnchorLocal), default);

        static float Rank(int plant) => plant * .618034f % 1f;
    }

    /// <summary>The bytes of every update so far.</summary>
    internal List<long> Updates { get; } = [];
    internal IReadOnlyList<Upload> Uploads => _uploads;
    internal Upload Of(string name) => _uploads.Single(upload => upload.Name == name);
    internal int LastPublished => _uploads.Any(upload => upload.PublishedAt < 0) ? -1 : _uploads.Max(upload => upload.PublishedAt);
    internal bool Released { get; private set; }

    internal void Draw(int frame)
    {
        _scene.Camera.Frame(FarOrigin + new Vector3(frame * .04f, .4f, 0f), new Vector3(5.4f, 1.9f, 4.4f));
        _scene.EffectTimeSeconds = frame / 30f;
        if (LastPublished < 0) Advance(frame);
        // An origin counts from the next Begin on.
        else if (frame == LastPublished + OriginMoves) _scene.RenderOrigin = FarOrigin + new Vector3(256f, 0f, -256f);
        else if (frame == LastPublished + DrawnFrames && !Released) Release();

        _scene.AddLight(World(1.4f, 2.1f, 1.2f).Translation, new Color(1f, .8f, .5f), 6f, 1.2f, LightShadow.Static(1));
        _scene.AddLight(World(-1.7f, 1.8f, -.6f).Translation, new Color(.5f, .7f, 1f), 6f, 1f, LightShadow.Static(2));
        _scene.Draw(_floor, World(0f, -.35f, 0f), new Color(.45f, .5f, .42f));
        if (Of("ground") is { Drawn: true } ground)
        {
            Place(ground, Matrix4x4.CreateTranslation(-3.6f, -1.2f, 1.6f), 1);
            Place(ground, Matrix4x4.CreateRotationY(.4f) * Matrix4x4.CreateTranslation(-1.1f, -1.2f, 2.6f), 2);
        }
        if (Of("part") is { Drawn: true } part)
            Place(part, Matrix4x4.CreateRotationY(.7f + .05f * frame) * Matrix4x4.CreateTranslation(-3f, -.5f, 3.1f), 3);
        Sow("plants", _anchor, frame);
        _scene.DrawFoliage(_weeds, FarOrigin, Breeze);
        Sow("hedge", _hedgeAnchor, frame);
        if (Of("pool") is { Drawn: true } pool)
            _scene.DrawWater(new WaterSurfaceMesh(_access.MeshOf(pool.Resource), _anchor, Matrix4x4.CreateTranslation(-1.6f, -1f, 3.9f), new WaterLook()));
    }

    static FoliageRenderSettings Breeze => new() { DrawRadius = 30f, DistantDensity = 1f, WindStrength = .5f, WindDirection = new(1f, .4f) };

    /// <summary>The hedge once shows without a shadow, once casts without showing, and once has a time and a seed of its own.</summary>
    void Sow(string name, RenderAnchor anchor, int frame)
    {
        if (_uploads.Find(upload => upload.Name == name) is not { Drawn: true } field) return;
        int own = name == "hedge" && LastPublished >= 0 ? frame - LastPublished : 0;
        _scene.DrawPreparedFoliage(field.Resource, new Vector3(-.5f, 0f, 1f), Breeze, anchor,
            [new FoliageInteractor(new Vector3(-1f + .1f * frame, -1f, 1.2f), 1.4f, .4f, .5f)], colour: own != OriginMoves + 1, shadows: own != OriginMoves + 2,
            timeSeconds: own == OriginMoves + 3 ? 7.25 : null, windSeed: own == OriginMoves + 3 ? 40961 : 0);
    }

    void Place(Upload upload, in Matrix4x4 at, ulong key) =>
        _access.DrawResourceAnchored(upload.Resource, new RigidInstanceDraw(default, at) { Motion = MotionKey.From(key) }, _anchor);

    // The device is idle before readiness is asked for, so both renderers see the end of a transfer in the same frame.
    void Advance(int frame)
    {
        foreach (var upload in _uploads.Where(upload => !upload.Drawn))
            foreach (long allowance in Allowances) Updates.Add(upload.Work.Advance(allowance));
        _scene.CompleteResourceUploads();
        foreach (var upload in _uploads.Where(upload => !upload.Drawn && upload.Work.Ready))
            (upload.Resource, upload.PublishedAt) = (upload.Work.Publish(), frame);
        // Their patches name the mesh of the part.
        if (_uploads.Count > MeshUploads || Of("part") is not { Drawn: true } part) return;
        Begin("plants", Plants(_bush, _access.MeshOf(part.Resource), _anchor));
        Begin("hedge", Plants(_bush, _access.MeshOf(part.Resource), _hedgeAnchor));
    }

    void Release()
    {
        foreach (var upload in Enumerable.Reverse(_uploads))
        {
            _scene.ReleaseResource(upload.Resource);
            upload.Resource = default;
        }
        Released = true;
    }

    void Begin(string name, SceneUploadData data)
    {
        var reservation = new NativeUploadReservation(_scene.MeasureResourceUpload(data));
        _uploads.Add(new(name, _scene.PrepareResourceUpload(data, reservation), reservation));
    }

    static Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(FarOrigin + new Vector3(x, y, z));

    public void Dispose()
    {
        foreach (var upload in _uploads) upload.Work.Dispose();
        _weeds.Dispose();
    }
}
