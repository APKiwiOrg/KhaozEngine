using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererMaterialTests(ITestOutputHelper output)
{
    internal const string NormalFixture = nameof(GoldenSnapshotTests.Golden3D_NormalRoughness);

    [NativeRendererCandidateTheory]
    [InlineData(NormalFixture)]
    public void NormalRoughnessMatchesManagedAndGolden(string fixture)
    {
        using var gpu = OpenCandidate();
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                PairedRendererParity.Run(gpu.GpuDevice, "scene3d_normalmap", width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, frames: frames, shadows: shadows, compareEveryFrame: true, compareUploads: (managed, native, _) =>
                {
                    var image = new DecodedImage([128, 128, 255, 255], 1, 1);
                    CompareMaterial(native, 0, new GltfMaterialMaps(null, image, image),
                        managed.ModelForTests.MaterialAnisotropy, gpu.GpuDevice);
                });
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(16)]
    [InlineData(1)]
    public void GrazingGroundMatchesManaged(int anisotropy)
    {
        using var gpu = OpenCandidate();
        bool golden = anisotropy == 16;
        byte[]? final = null;
        PairedRendererParity.Run(gpu.GpuDevice, golden ? "scene3d_material_anisotropy" : "material_trilinear",
            320, 180, scene =>
            {
                var mesh = MaterialAnisotropyGoldenTests.LoadGround(scene, anisotropy);
                return _ => scene.Draw(mesh, Matrix4x4.Identity);
            }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            captureComparison: pixels => final = pixels,
            compareUploads: (_, native, _) => CompareMaterial(native, 0, GroundMaps, anisotropy, gpu.GpuDevice));
        CheckValidation(gpu.GpuDevice);
        if (golden)
            GoldenCompare.AssertAgainstFamily("scene3d_material_anisotropy", final!, 320, 180, gpu.GpuDevice.Backend);
    }

    static GltfMaterialMaps GroundMaps => new(new DecodedImage([255, 255, 255, 255], 1, 1), null, null);

    [NativeRendererCandidateTheory]
    [InlineData("shared")]
    [InlineData("fill")]
    [InlineData("completed")]
    public void SharedMapsSurviveReleaseAndReload(string source)
    {
        using var gpu = OpenCandidate();
        if (source == "completed")
        {
            CompletedFillKeepsItsFirstPixels(gpu.GpuDevice);
            CheckValidation(gpu.GpuDevice);
            return;
        }
        bool pendingFill = source == "fill";
        var pixels = new DecodedImage([240, 64, 92, 255, 20, 90, 255, 0, 52, 32, 22, 255, 200, 150, 120, 255],
            2, 2, "shared");
        var maps = new GltfMaterialMaps(pixels, null, pixels, .5f, pixels, new(1.4f, .2f, .75f));
        var other = new GltfMaterialMaps(null, null, pixels, 0, null, new(.07f, .3f, .05f));
        int observed = 0;
        PairedRendererParity.Run(gpu.GpuDevice, pendingFill ? "material_fill" : "material_shared", 144, 96, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f, 2f, 2f));
            var box = MeshPrimitives.Box();
            var data = new SceneUploadData(box, new GltfMaterialMaps(pixels, null, null), null, default);
            using var upload = pendingFill ? scene.PrepareResourceUpload(data,
                new NativeUploadReservation(scene.MeasureResourceUpload(data))) : null;
            if (upload is not null)
            {
                long geometry = scene.MeasureResourceUpload(new SceneUploadData(box, null, null, default)).TransferBytes;
                long throughFirstRow = geometry + pixels.Width * 4;
                Assert.Equal(throughFirstRow, upload.Advance(throughFirstRow));
            }
            var bundle = scene.LoadSurfaceMaps(maps);
            if (upload is not null) Assert.Equal(0, upload.Advance(long.MaxValue));
            Assert.Equal(bundle.Albedo, bundle.Roughness);
            Assert.Equal(bundle.Albedo, bundle.Emissive);
            var first = scene.LoadMesh(box, maps);
            var second = scene.LoadMesh(box, other);
            var original = scene.NativeTextureToken(bundle.Emissive);
            if (scene.NativeRendererTokenForTests != 0) Assert.NotEqual(0ul, original);
            scene.UnloadSurfaceMaps(bundle);
            return frame =>
            {
                if (frame == 1) scene.UnloadMesh(first);
                if (frame == 2)
                {
                    scene.UnloadMesh(second);
                    Assert.Equal(0, scene.ResidentMaterialTextureCount);
                    Assert.Equal(0, scene.ResidentMaterialTextureBytes);
                    first = scene.LoadMesh(box, maps);
                    var fresh = scene.LoadSurfaceMaps(maps);
                    if (original != 0) Assert.NotEqual(original, scene.NativeTextureToken(fresh.Albedo));
                    scene.UnloadSurfaceMaps(fresh);
                }
                Assert.Equal(1, scene.ResidentMaterialTextureCount);
                Assert.Equal(20, scene.ResidentMaterialTextureBytes);
                if (frame != 1) scene.Draw(first, Matrix4x4.CreateTranslation(-.6f, 0, 0));
                if (frame < 2) scene.Draw(second, Matrix4x4.CreateTranslation(.6f, 0, 0));
                scene.Post.Quality.MaterialAnisotropy = frame == 0 ? 1 : 8;
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            int frame = observed++;
            CompareMaterial(native, 0, frame == 1 ? other : maps, managed.ModelForTests.MaterialAnisotropy, gpu.GpuDevice);
            if (frame == 0) CompareMaterial(native, 1, other, managed.ModelForTests.MaterialAnisotropy, gpu.GpuDevice);
            CompareInstances(managed, native, trace);
        });
        Assert.Equal(3, observed);
        CheckValidation(gpu.GpuDevice);
    }

    void CompletedFillKeepsItsFirstPixels(IGpuDevice device)
    {
        var red = new DecodedImage([255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255], 2, 2, "shared");
        var blue = new DecodedImage([0, 0, 255, 255], 1, 1, "shared");
        var borrower = new GltfMaterialMaps(blue, null, null, 0, blue, Vector3.One);
        var captures = new List<byte[]>();
        PairedRendererParity.Run(device, "material_completed", 144, 96, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Camera.Frame(Vector3.Zero, new Vector3(2, 2, 2));
            var box = MeshPrimitives.Box();
            var data = new SceneUploadData(box, new GltfMaterialMaps(red, null, null), null, default);
            using var upload = scene.PrepareResourceUpload(data,
                new NativeUploadReservation(scene.MeasureResourceUpload(data)));
            upload.Advance(long.MaxValue);
            device.WaitForIdle();
            Assert.True(upload.Ready);
            var owner = upload.Publish();
            var mesh = scene.LoadMesh(box, borrower);
            return frame =>
            {
                if (frame == 1) scene.ReleaseResource(owner);
                if (frame == 2)
                {
                    scene.UnloadMesh(mesh);
                    Assert.Equal(0, scene.ResidentMaterialTextureCount);
                    mesh = scene.LoadMesh(box, borrower);
                }
                Assert.Equal(frame == 2 ? 4 : 20, scene.ResidentMaterialTextureBytes);
                scene.Draw(mesh, Matrix4x4.Identity);
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true, captureComparison: captures.Add);
        Assert.Equal(captures[0], captures[1]);
        const int centre = (48 * 144 + 72) * 4;
        Assert.True(captures[0][centre] > captures[0][centre + 2]);
        Assert.True(captures[2][centre] < captures[2][centre + 2]);
    }

    [NativeRendererCandidateTheory]
    [InlineData(1.25f)]
    public void CutoffAboveOneDiscardsOpaqueAlbedoAndItsShadow(float cutoff)
    {
        using var gpu = OpenCandidate();
        var captures = new List<byte[]>();
        var settings = new ShadowSettings { Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256 };
        int observed = 0;
        PairedRendererParity.Run(gpu.GpuDevice, "material_all_discard", 192, 128, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.LightDirection = AlphaCutoutShadowGpuTests.Light;
            AlphaCutoutShadowGpuTests.FrameProbeCamera(scene.Camera);
            var floor = scene.LoadMesh(MeshPrimitives.Tile(60f, .1f));
            var box = MeshPrimitives.Box();
            var white = scene.LoadTexture([255, 255, 255, 255], 1, 1);
            var visible = scene.LoadMesh(box, new Scene3D.SurfaceMaps(white, alphaCutoff: 1));
            var discarded = scene.LoadMesh(box, new Scene3D.SurfaceMaps(white, alphaCutoff: cutoff));
            return frame =>
            {
                scene.Draw(floor, Matrix4x4.Identity);
                if (frame < 2) scene.Draw(frame == 0 ? visible : discarded, AlphaCutoutShadowGpuTests.BoxXform);
            };
        }, output, compareGolden: false, frames: 3, shadows: settings, compareEveryFrame: true,
        compareCascadeUploads: true, captureComparison: captures.Add, compareUploads: (managed, native, trace) =>
        {
            if (observed++ != 1) return;
            Assert.True(native.LastShadowPassDiagnostics.Rendered);
            var maps = new GltfMaterialMaps(new DecodedImage([255, 255, 255, 255], 1, 1), null, null, cutoff);
            CompareMaterial(native, 1, maps, managed.ModelForTests.MaterialAnisotropy, gpu.GpuDevice);
            byte[] packed = CompareInstances(managed, native, trace);
            Assert.Equal(cutoff, MemoryMarshal.Read<float>(packed.AsSpan(128 + 104)));
        });
        Assert.NotEqual(captures[0], captures[1]);
        Assert.Equal(captures[1], captures[2]);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("indirect_fallback")]
    [InlineData("indirect_combined")]
    public void IndirectAndEmissiveMatchManaged(string label)
    {
        using var gpu = OpenCandidate();
        bool combined = label == "indirect_combined";
        var shadows = new ShadowSettings
        {
            Mode = combined ? ShadowMode.ShadowMap : ShadowMode.Off,
            ShadowMapResolution = 256, ShadowCascadeCount = 3, ShadowNearDistance = 8, ShadowMaxDistance = 42,
        };
        var maps = combined
            ? new GltfMaterialMaps(new DecodedImage([128, 240, 200, 255], 1, 1),
                new DecodedImage([144, 112, 250, 255], 1, 1), new DecodedImage([18, 61, 133, 255], 1, 1), .5f,
                new DecodedImage([220, 127, 97, 255], 1, 1), new(.08f, .65f, 1.3f))
            : new GltfMaterialMaps(null, null, null, 0, null, new(.08f, .65f, 1.3f));
        int observed = 0;
        PairedRendererParity.Run(gpu.GpuDevice, label, 160, 112, scene =>
        {
            var draw = combined ? NativeRendererWave3Tests.Setup(scene, NativeRendererPostTests.MakeLook()) : null;
            if (!combined)
            {
                scene.Post.UseSmoothPreset();
                scene.Post.RenderScale = RenderScale.MatchViewport;
                scene.Post.Background = BackgroundMode.Solid;
                scene.Post.AmbientColor = new Color(.17f, .32f, .23f);
                scene.Camera.Frame(Vector3.Zero, new Vector3(2, 2, 2));
            }
            var glow = scene.LoadMesh(MeshPrimitives.Box(), maps);
            var plain = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                scene.Post.IndirectDiffuse = frame == 2 && !combined
                    ? IndirectDiffuseMode.Uniform : IndirectDiffuseMode.Directional;
                if (!combined && frame == 1)
                    scene.Post.AmbientIrradiance = IrradianceSH.SkyAndGround(new(.2f, .4f, .8f), new(.5f, .1f, .3f));
                scene.Draw(glow, Matrix4x4.CreateTranslation(-.7f, .5f, 0));
                scene.Draw(plain, Matrix4x4.CreateTranslation(.6f, .5f, 0));
                draw?.Invoke(frame);
            };
        }, output, compareGolden: false, frames: 3, shadows: shadows, compareEveryFrame: true,
        compareCascadeUploads: combined, compareUploads: (managed, native, trace) =>
        {
            NativeRendererAtmosphereTests.CompareEnvironmentUploads(managed, native, trace);
            CompareMaterial(native, 0, maps, 16, gpu.GpuDevice);
            CompareMaterial(native, 1, default, 16, gpu.GpuDevice);
            if (combined)
            {
                Assert.True(native.LastShadowPassDiagnostics.Active);
                if (observed > 0) Assert.True(native.PointShadowedLights > 0);
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: false);
                NativeRendererPostTests.ComparePostUploads(gpu.GpuDevice, managed, native, trace, fxaa: true);
            }
            observed++;
        });
        Assert.Equal(3, observed);
        CheckValidation(gpu.GpuDevice);
    }

    internal static byte[] CompareInstances(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        var buffer = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_RIGID_INSTANCES);
        var expected = Assert.Single(trace.Uploads, entry => ReferenceEquals(entry.Buffer, buffer)).Data!;
        byte[] packed = new byte[expected.Length];
        Assert.Equal(expected.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_RIGID_INSTANCES, packed));
        Assert.Equal(expected, packed);
        return packed;
    }

    internal static void CompareMaterial(Scene3D native, int run, GltfMaterialMaps maps, int anisotropy, IGpuDevice gpu)
    {
        using var device = new FakeGpuDevice();
        var writes = new Dictionary<IGpuBuffer, byte[]>();
        device.OnUniformWrite = (buffer, bytes) => writes[buffer] = bytes;
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm),
            renderer: RendererKind.Managed);
        scene.Post.Quality.MaterialAnisotropy = gpu.Capabilities.SamplerAnisotropy ? anisotropy : 1;
        scene.Begin();
        var mesh = scene.LoadMesh(MeshPrimitives.Box(), maps);
        var defaults = Assert.IsType<FakeResourceSet>(scene.ModelDefaultResourcesForTests.Set);
        var set = Assert.IsType<FakeResourceSet>(scene.MeshMaterialSetForTests(mesh) ?? defaults);
        uint changed = 0;
        foreach (int slot in new[] { 3, 4, 5, 6, 18, 19, 20, 21, 22 })
            if (!ReferenceEquals(set.Resources[slot], defaults.Resources[slot])) changed |= 1u << slot;
        const khaoz_render_image_kind kind = KHAOZ_RENDER_IMAGE_RIGID_MATERIALS;
        byte[] bytes = new byte[native.CopyNativePackedImage(kind, [])];
        Assert.Equal(bytes.Length, native.CopyNativePackedImage(kind, bytes));
        var row = bytes.AsSpan(run * 24, 24);
        Assert.Equal(writes[(IGpuBuffer)set.Resources[22]], row[..16].ToArray());
        Assert.Equal(maps.AlphaCutoff, MemoryMarshal.Read<float>(row[16..]));
        Assert.Equal(changed, MemoryMarshal.Read<uint>(row[20..]));
    }
}
