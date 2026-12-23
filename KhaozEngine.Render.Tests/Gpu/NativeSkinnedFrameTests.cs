using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeSkinnedFrameTests
{
    const int Extent = 64, HeaderSlotBytes = 256;
    static readonly Vector3 FarOrigin = new(65536f, 0f, -32768f);

    // Two frames without skins, then one with them, then the first scene again.
    [NativeRendererCandidateTheory]
    [InlineData("one skin", 1)]
    [InlineData("shared mesh", 2)]
    [InlineData("two materials", 2)]
    [InlineData("views", 2)]
    [InlineData("shadow only", 1)]
    [InlineData("grown bounds", 1)]
    [InlineData("culled", 1)]
    [InlineData("dissolving", 2)]
    [InlineData("cpu skinning", 1)]
    [InlineData("far origin", 1)]
    [InlineData("second view", 1)]
    [InlineData("static light", 1)]
    [InlineData("dynamic light", 1)]
    [InlineData("past the light budget", 0)]
    [InlineData("motion turned on", 2)]
    public void ASkinnedFrameIsPreparedLikeManagedAndRefusedWithoutATrace(string scenario, int kept)
    {
        var managed = Run(RendererKind.Managed, scenario);
        var native = Run(RendererKind.Native, scenario);
        Assert.Equal(managed.Digest, native.Digest);
        Assert.Equal(managed.Counts, native.Counts);
        Assert.Equal(kept * HeaderSlotBytes, native.Headers.Length);
        // Managed fills only the slots its camera pass draws from, and none when it deforms on the CPU.
        if (managed.Counts.Drawn != 0 && scenario != "cpu skinning")
            Assert.Contains(managed.Uploads, upload => upload.Data.AsSpan().StartsWith(native.Headers));
        Assert.Equal(managed.NextFrame, native.NextFrame);
    }

    sealed record SkinnedFrame(ulong Digest, (int Drawn, int Culled) Counts, byte[] Headers,
        RecordingGpuCommandList.Upload[] Uploads, byte[] NextFrame);

    static SkinnedFrame Run(RendererKind renderer, string scenario)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Extent, Extent,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var shadows = new ShadowSettings { Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2 };
        using var scene = new Scene3D(device, target.Outputs, shadows, renderer: renderer);
        if (renderer == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
        using var commands = new RecordingGpuCommandList(device.Factory.CreateCommandList()) { CapturePayloads = true };
        var stage = new Stage(scene, scenario);
        bool secondView = scenario == "second view";

        for (int frame = 0; frame < 2; frame++) Draw(skins: false);
        Draw(skins: !secondView);
        if (secondView)
        {
            stage.DrawSkins();
            Record(refused: true);
        }
        ulong digest = Assert.IsType<ulong>(renderer == RendererKind.Native ? scene.LastNativePacketDigest : scene.LastManagedPacketDigest);
        var counts = scene.PreparedNativeSkins ?? (scene.DrawnSkinnedInstances, scene.CulledSkinnedInstances);
        byte[] headers = renderer == RendererKind.Native ? Headers() : [];
        RecordingGpuCommandList.Upload[] uploads = [.. commands.Uploads];
        Draw(skins: false);
        byte[] pixels = GpuReadback.ToRgba(device, texture, Extent, Extent);
        NativeRendererAtmosphereTests.CheckValidation(device);
        return new(digest, counts, headers, uploads, pixels);

        void Draw(bool skins)
        {
            scene.Begin();
            stage.DrawRigid();
            if (skins) stage.DrawSkins();
            scene.PrepareFrame(Extent, Extent);
            Record(refused: skins);
        }

        void Record(bool refused)
        {
            commands.Clear();
            using (GpuRecording.Open(device, commands.Inner, nameof(NativeSkinnedFrameTests)))
            {
                if (renderer == RendererKind.Managed) scene.RenderInternal(commands, Extent, Extent, target);
                else if (!refused) scene.RenderInternal(commands.Inner, Extent, Extent, target);
                else
                {
                    Assert.False(scene.TryRecordNativeFrame(commands.Inner, Extent, Extent, target, out var failure));
                    Assert.Equal(NativeRendererFeature.Skinning, failure.ToException().Feature);
                    Assert.Equal(default, failure.RecordResults);
                }
            }
            device.Submit(commands.Inner);
        }

        byte[] Headers()
        {
            const khaoz_render_image_kind kind = khaoz_render_image_kind.KHAOZ_RENDER_IMAGE_SKINNED_HEADERS;
            var bytes = new byte[scene.CopyNativePackedImage(kind, [])];
            Assert.Equal(bytes.Length, scene.CopyNativePackedImage(kind, bytes));
            return bytes;
        }
    }

    sealed class Stage
    {
        readonly Scene3D _scene;
        readonly string _scenario;
        readonly Vector3 _origin;
        readonly MeshHandle _box, _floor;
        readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.3f, 2f, 8, 8, 4, Axis.Y);
        readonly SkinnedMeshHandle _skin, _other;
        readonly SkinnedMeshHandle[] _views;

        internal Stage(Scene3D scene, string scenario)
        {
            _scene = scene;
            _scenario = scenario;
            _origin = scenario == "far origin" ? FarOrigin : Vector3.Zero;
            if (scenario == "far origin") scene.RenderOrigin = FarOrigin;
            scene.UseGpuSkinning = scenario != "cpu skinning";
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Quality.Shadows.PointShadows.Enabled = true;
            scene.Post.Quality.Shadows.PointShadows.MaxDynamicLightsPerFrame = 1;
            scene.Post.LightDirection = new Vector3(.4f, -1f, .3f);
            scene.Camera.Frame(_origin, new Vector3(5f, 3f, 5f));
            _box = scene.LoadMesh(MeshPrimitives.Box(.5f));
            _floor = scene.LoadMesh(MeshPrimitives.Plane(6f, 6f));
            _skin = scene.LoadSkinnedMesh(_tube);
            var albedo = scene.LoadTexture([200, 90, 40, 255], 1, 1);
            _other = scene.LoadSkinnedMesh(_tube, new Scene3D.SurfaceMaps(albedo, alphaCutoff: .5f));
            var moved = _tube.Vertices.Select(vertex => vertex.Position * 1.25f).ToArray();
            _views =
            [
                scene.CreateSkinnedMeshView(_other, _tube.Indices32.AsSpan(0, _tube.Indices32.Length / 6 * 3)),
                scene.CreateSkinnedMeshView(_skin, _tube.Indices32.AsSpan(3), moved),
            ];
        }

        internal void DrawRigid()
        {
            _scene.DebugView = SceneDebugView.None;
            _scene.Draw(_floor, World(0f, -1f, 0f));
            _scene.Draw(_box, World(1.5f, 0f, 0f));
            _scene.AddLight(_origin + new Vector3(0f, 2f, 1f), Color.White, 5f, 2f, new LightShadow(LightShadowMode.Static, 1));
        }

        internal void DrawSkins()
        {
            var bent = MotionTestScene.Bent(_tube, .25f);
            var one = new SkinnedInstanceDraw(_skin, World(0f, 0f, 0f))
            {
                Tint = new Color(.5f, .75f, 1f), Material = new Material(new Color(.1f, 0f, .2f), .25f, 24f), Motion = MotionKey.From(3),
            };
            switch (_scenario)
            {
                case "shared mesh":
                    _scene.DrawSkinned(one, bent);
                    _scene.DrawSkinned(one with { Model = World(-1f, 0f, .5f), Motion = MotionKey.None }, _tube.RestPose);
                    break;
                case "two materials":
                    _scene.DrawSkinned(one, bent);
                    _scene.DrawSkinned(one with { Mesh = _other, Model = World(-1f, 0f, .5f) }, bent);
                    break;
                case "views":
                    foreach (var view in _views) _scene.DrawSkinned(one with { Mesh = view }, bent);
                    break;
                case "shadow only":
                    // Out of the lamp's reach, on the way from the sun to the view.
                    _scene.DrawSkinned(one with { Model = World(-4f, 10f, -3f), ShadowOnly = true }, bent);
                    break;
                case "grown bounds":
                    _scene.GrowSkinnedBounds(_skin, new MeshBounds(new Vector3(-150f), new Vector3(150f)));
                    _scene.DrawSkinned(one with { Model = World(0f, 0f, 200f), ShadowOnly = true }, bent);
                    break;
                case "culled":
                    _scene.DrawSkinned(one with { Model = World(500f, 0f, 0f) }, bent);
                    _scene.DrawSkinned(one with { Model = World(0f, 0f, 500f), ShadowOnly = true }, bent);
                    _scene.DrawSkinned(one, bent);
                    break;
                case "dissolving":
                    var eroding = one with { Dissolve = .4f, DissolveEdgeWidth = .1f, DissolveEdgeColor = new Color(1f, .5f, 0f) };
                    _scene.DrawSkinned(eroding, bent);
                    _scene.DrawSkinned(eroding with { DissolveComplement = 1f, InvertShadowDissolve = true }, bent);
                    break;
                case "static light" or "dynamic light" or "past the light budget":
                    var mode = _scenario == "static light" ? LightShadowMode.Static : LightShadowMode.Dynamic;
                    if (_scenario == "past the light budget") Lamp(0f, mode);
                    Lamp(200f, mode);
                    _scene.DrawSkinned(one with { Model = World(0f, 0f, 200f) }, bent);
                    break;
                case "motion turned on":
                    // A keyed skin queued before the frame writes motion is told apart from one queued after.
                    _scene.DrawSkinned(one, bent);
                    _scene.DebugView = SceneDebugView.MotionVectors;
                    _scene.DrawSkinned(one with { Model = World(-1f, 0f, .5f), Motion = MotionKey.From(4) }, bent);
                    break;
                default:
                    _scene.DrawSkinned(one, bent);
                    break;
            }
        }

        void Lamp(float z, LightShadowMode mode) =>
            _scene.AddLight(_origin + new Vector3(0f, 2f, z), Color.White, 5f, 2f, new LightShadow(mode, 2));

        Matrix4x4 World(float x, float y, float z) => Matrix4x4.CreateTranslation(_origin + new Vector3(x, y, z));
    }
}
