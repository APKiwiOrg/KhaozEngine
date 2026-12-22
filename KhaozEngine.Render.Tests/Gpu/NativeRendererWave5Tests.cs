using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWave5Tests(ITestOutputHelper output)
{
    const int Width = 160, WideWidth = 224, Height = 112;
    const int Frames = 5;
    const int DirectionalShadowFrames = 2;
    const int SecondViewFrame = 3;

    [NativeRendererCandidateTheory]
    [InlineData("lit")]
    [InlineData("motion")]
    public void DecalsAndMotionMatchManagedThroughTheImagePipeline(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool motion = row == "motion";
        string label = "wave5_" + row;
        var maps = Maps(flatNormal: false);
        var look = NativeRendererPostTests.MakeLook();
        RequireVisibleInputs(device, label, maps, look);

        var repeats = new Dictionary<Scene3D, RepeatView>();
        bool repeatCompared = false;
        int observed = 0;
        PairedRendererParity.Run(device, label, Width, Height, scene =>
        {
            var (draw, drawSecondView) = Setup(scene, maps, look, motion);
            return frame =>
            {
                if (frame == SecondViewFrame + 1)
                {
                    scene.PrepareFrame(WideWidth, Height);
                    drawSecondView();
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                draw(frame);
            };
        }, output, compareGolden: false, frames: Frames, shadows: Shadows(), compareEveryFrame: true,
            repeatRender: frame => frame == SecondViewFrame + 1,
            verifyFrame: scene => Assert.Equal(scene.DebugView == SceneDebugView.MotionVectors ? 1 : 4, scene.RenderTargetSampleCount),
            compareUploads: (managed, native, trace) =>
            {
                int frame = observed++;
                bool directional = frame < DirectionalShadowFrames, vectors = motion && frame < Frames - 1;
                repeatCompared |= CompareRepeats(device, label + "_second_view", repeats, managed, native, WideWidth, Height, output);
                Compare(managed, native, trace);
                CompareEnvironmentUploads(managed, native, trace);
                NativeRendererScreenEffectsTests.CompareUploads(managed, native, trace);
                NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
                NativeRendererPostTests.ComparePostUploads(device, managed, native, trace, fxaa: true);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                NativeRendererMaterialTests.CompareMaterial(native, 0, maps, managed.ModelForTests.MaterialAnisotropy, device);
                if (directional) PairedCascadeUploads.Compare(managed, native, trace);
                Assert.Null(native.ColorGradeFailure);

                khaoz_render_atmosphere_counts luts = default;
                var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref luts, 1));
                Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS, bytes));
                Assert.Equal((uint)managed.AtmosphereForTests.StaticBuildCount, luts.static_builds);
                Assert.Equal((uint)managed.AtmosphereForTests.SkyViewDrawCount, luts.sky_view_draws);

                var shadows = native.LastShadowPassDiagnostics;
                int decalBytes = Unsafe.SizeOf<GroundDecalRenderer.DecalInstance>();
                int blobs = Rows(KHAOZ_RENDER_IMAGE_BLOB_DECAL_INSTANCES, decalBytes);
                int decals = Rows(KHAOZ_RENDER_IMAGE_GROUND_DECAL_INSTANCES, decalBytes);
                int poses = Rows(KHAOZ_RENDER_IMAGE_MOTION_TRANSFORMS, 64);
                bool frozen = Rows(KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE, 16) == 1;
                output.WriteLine($"{label} frame {frame} recorded {native.RenderTargetSampleCount}x MSAA, " +
                    $"{shadows.CascadeCount} cascades with {shadows.TotalDrawCalls} caster draws, {blobs} blobs, {decals} ground decals, " +
                    $"{poses} previous poses, frozen crossfade {frozen}, {luts.static_builds} static LUT builds and " +
                    $"{luts.sky_view_draws} sky-view draws.");
                Assert.Equal(directional, shadows.Active);
                Assert.Equal(directional, blobs == 0);
                Assert.True(decals > 0);
                Assert.Equal(vectors && frame > 0, poses > 0);
                Assert.Equal(vectors && frame > 0, native.LastTemporalDiagnostics.HistoryValid);
                Assert.Equal(frame is 1 or 2, frozen);
                for (int lane = 1; lane <= 3; lane++)
                    Assert.NotEqual(Vector3.Zero, native.Post.AmbientIrradiance.Coefficient(lane));

                int Rows(khaoz_render_image_kind kind, int stride) => native.CopyNativePackedImage(kind, []) / stride;
            });
        Assert.Equal(Frames, observed);
        Assert.True(repeatCompared);
        CheckValidation(device);
    }

    void RequireVisibleInputs(IGpuDevice device, string label, GltfMaterialMaps maps, ColorGradeLut look)
    {
        const int lit = Frames - 1;
        byte[] reference = Capture(lit, maps);
        Require("a flat normal map", reference, Capture(lit, Maps(flatNormal: true)));
        Require("zeroed directional irradiance", reference, Capture(lit, maps, zeroDirectionalLanes: true));
        Require("no blob shadows", reference, Capture(lit, maps, shadows: false));
        Require("no directional shadows", Capture(0, maps), Capture(0, maps, shadows: false));

        void Require(string change, byte[] before, byte[] after)
        {
            var difference = PairedPixelComparison.Compare(0, 0, before, after, Width, Height);
            output.WriteLine($"{label} with {change}. Maximum channel difference {difference.MaxChannelDifference}/255. " +
                $"{difference.PixelsAboveBar}/{Width * Height} pixels above the paired bar.");
            Assert.True(difference.PixelsAboveBar > Width * Height / 100);
        }

        byte[] Capture(int frame, GltfMaterialMaps surface, bool zeroDirectionalLanes = false, bool shadows = true)
        {
            using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var target = device.Factory.CreateFramebuffer(null, texture);
            using var scene = new Scene3D(device, target.Outputs, Shadows(), renderer: RendererKind.Managed);
            var modelFrame = scene.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_MODEL_FRAME);
            using var commands = new RecordingGpuCommandList(device.Factory.CreateCommandList())
            {
                MapUpload = (buffer, bytes) =>
                {
                    if (zeroDirectionalLanes && ReferenceEquals(buffer, modelFrame))
                        bytes.AsSpan((int)IndirectUniforms.TailOffset + 2 * 16, 3 * 16).Clear();
                },
            };
            try
            {
                var (draw, _) = Setup(scene, surface, look, motion: false);
                scene.Begin();
                draw(frame);
                if (!shadows) scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
                scene.PrepareFrame(Width, Height);
                using (GpuRecording.Open(device, commands.Inner, nameof(RequireVisibleInputs)))
                    scene.RenderInternal(commands, Width, Height, target);
                device.Submit(commands.Inner);
                return GpuReadback.ToRgba(device, texture, Width, Height);
            }
            finally
            {
                device.WaitForIdle();
            }
        }
    }

    static ShadowSettings Shadows() => new()
    {
        Mode = ShadowMode.ShadowMap,
        ShadowMapResolution = 256,
        ShadowCascadeCount = 3,
        ShadowNearDistance = 8f,
        ShadowMaxDistance = 42f,
        BlobOpacity = .7f,
        BlobFadeHeight = 3f,
    };

    static (Action<int> Draw, Action DrawSecondView) Setup(Scene3D scene, GltfMaterialMaps maps, ColorGradeLut look, bool motion)
    {
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Quality.AntiAliasing = AntiAliasing.Msaa(4, postFxaa: true);
        post.Hdr.Enabled = true;
        post.IndirectDiffuse = IndirectDiffuseMode.Directional;
        post.Outline = true;
        post.Bloom.Enabled = true;
        post.Bloom.Threshold = .7f;
        post.ColorGrade.Look = look;
        post.ColorGrade.Strength = .5f;
        var sun = new Vector3(.55f, .6f, -.45f);
        post.LightDirection = -sun;
        post.Background = BackgroundMode.Sky;
        post.Sky.Anchor = SunAnchor.World;
        post.Sky.Horizon = SkyHorizon.World;
        post.Sky.SunDirectionOverride = sun;
        post.Atmosphere.Enabled = true;
        post.Atmosphere.HazeDensityPerKm = .75f;
        post.Atmosphere.AerialDistanceScale = 200f;

        var camera = new FlyCamera3D { NearPlane = .25f, FarPlane = 65f };
        scene.CameraOverride = camera;
        scene.RenderOrigin = new Vector3(-8f, 1f, 5f);
        var floor = scene.LoadMesh(TangentFloor(), maps);
        var box = scene.LoadMesh(MeshPrimitives.Box());
        var dissolve = new CameraDissolve(0f, 1f);
        scene.ScreenTransition = dissolve;
        return (Draw, DrawSecondView);

        void Draw(int frame)
        {
            post.Quality.Shadows.Mode = frame < DirectionalShadowFrames ? ShadowMode.ShadowMap : ShadowMode.Blob;
            scene.DebugView = motion && frame < Frames - 1 ? SceneDebugView.MotionVectors : SceneDebugView.None;
            if (frame == 1)
            {
                dissolve.Begin();
                dissolve.Update(0f, true);
            }
            dissolve.Update(.4f, true);
            camera.AspectRatio = (float)Width / Height;
            camera.Position = new Vector3(.2f + frame * .22f, 2.6f, -5.2f + frame * .18f);
            camera.Yaw = frame * .03f;
            camera.Pitch = -.42f;
            scene.EffectTimeSeconds = .37f + frame * .53f;

            scene.Draw(floor, Matrix4x4.Identity);
            scene.Draw(box, Matrix4x4.CreateScale(.6f, 2.2f, .6f) * Matrix4x4.CreateTranslation(1.9f, 1.1f, .9f),
                new Color(.34f, .57f, .67f));
            var walker = new Vector3(-1.1f + frame * .3f, .5f, .3f);
            var lamp = new Vector3(.8f, 1.1f + frame * .15f, -.6f);
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateRotationY(frame * .2f) * Matrix4x4.CreateTranslation(walker))
            {
                Tint = new Color(.66f, .38f, .23f),
                Motion = MotionKey.From(5),
            });
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateScale(.5f) * Matrix4x4.CreateTranslation(lamp))
            {
                Tint = Color.Black,
                Material = Material.Glowing(new Color(2.8f, .81f, .42f)),
                Motion = MotionKey.From(7),
            });
            scene.AddShadowBlob(new ShadowBlob(walker, 0f, .9f));
            scene.AddShadowBlob(new ShadowBlob(lamp, 0f, .6f, .8f, lamp.Y));
            for (int i = 0; i < 9; i++) scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, frame));
            scene.DrawDistortion(new DistortionSprite
            {
                Position = new(-.3f, .9f, -.8f), Size = 1.7f, Shape = DistortionShape.Heat, ShapeParam = .52f,
                Strength = 2.5f, Seed = .73f, LifeNorm = .35f, Rotation = .74f, SoftFadeScale = 1.4f,
            });
            scene.DrawDistortion(new DistortionSprite
            {
                Position = new(1.2f, .23f, .4f), Size = 1.45f, Shape = DistortionShape.Lens, Strength = -1.6f,
                Orientation = ParticleOrientation.FlatGround, SoftFadeScale = -1f,
            });
        }

        void DrawSecondView()
        {
            scene.EffectTimeSeconds += .4f;
            camera.AspectRatio = (float)WideWidth / Height;
            camera.Position += new Vector3(1.2f, .3f, .4f);
            camera.Yaw -= .25f;
            scene.Draw(box, Matrix4x4.CreateTranslation(-1.6f, .5f, 1.8f), new Color(.9f, .2f, .3f));
            scene.AddShadowBlob(new ShadowBlob(new Vector3(-1.6f, .5f, 1.8f), 0f, .9f));
            for (int i = 10; i < 15; i++) scene.DrawGroundDecal(NativeRendererDecalTests.Decal(i, SecondViewFrame));
        }
    }

    static GltfMesh TangentFloor()
    {
        const float extent = 6f, repeat = 5f;
        return MeshAssembler.Build([Corner(0, 0), Corner(1, 0), Corner(1, 1), Corner(0, 0), Corner(1, 1), Corner(0, 1)]);

        static MeshCorner Corner(int u, int v) => new(new Vector3((u * 2 - 1) * extent, 0f, (v * 2 - 1) * extent),
            Vector3.UnitY, Vector4.One, new Vector2(u, v) * repeat);
    }

    static GltfMaterialMaps Maps(bool flatNormal)
    {
        const int size = 16;
        byte[] albedo = new byte[size * size * 4], normal = new byte[albedo.Length], roughness = new byte[albedo.Length],
            emissive = new byte[albedo.Length];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float tiltX = flatNormal ? 0f : (x - 7.5f) / 7.5f * .6f, tiltY = flatNormal ? 0f : ((y & 7) - 3.5f) / 3.5f * .45f;
                Write(albedo, new Vector3(.62f, .58f + (x & 4) * .04f, .5f));
                Write(normal, new Vector3(tiltX, tiltY, MathF.Sqrt(1f - tiltX * tiltX - tiltY * tiltY)) * .5f + new Vector3(.5f));
                Write(roughness, new Vector3(y / (size - 1f)));
                Write(emissive, x < 2 && y < 2 ? new Vector3(1f, .7f, .35f) : Vector3.Zero);

                void Write(byte[] map, Vector3 value)
                {
                    int texel = (y * size + x) * 4;
                    for (int channel = 0; channel < 3; channel++) map[texel + channel] = (byte)(value[channel] * 255f);
                    map[texel + 3] = byte.MaxValue;
                }
            }
        return new(new(albedo, size, size), new(normal, size, size), new(roughness, size, size), 0f,
            new(emissive, size, size), new(.9f, .8f, .7f));
    }
}
