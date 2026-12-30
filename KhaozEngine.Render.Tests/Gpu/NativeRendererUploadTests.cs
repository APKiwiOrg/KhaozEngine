using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_assets_stream;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererUploadTests(ITestOutputHelper output)
{
    const int Extent = 32;

    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMeshStagedOverManyUpdatesMatchesManaged(bool plainFirst)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var stages = new List<UploadStage>();
        int observed = 0, shown = 0;
        PairedRendererParity.Run(device, plainFirst ? "upload_after_plain" : "upload_before_plain", 208, 128, scene =>
            {
                stages.Add(new UploadStage(scene, plainFirst));
                return stages[^1].Draw;
            }, output, compareGolden: false, frames: UploadStage.Frames, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
                PointShadows = new PointShadowSettings { FaceResolution = 64 },
            }, compareBeforePixels: (managed, native, trace) =>
            {
                var (expected, actual) = (stages[0], stages[1]);
                Assert.Equal(expected.Updates, actual.Updates);
                Assert.Equal(expected.PublishedAt, actual.PublishedAt);
                // One scene can meet the fence of a release a frame before the other, so what comes back is counted at the end.
                if (actual.PublishedAt < 0 || actual.Model is not null)
                    Assert.Equal(expected.ModelReservation.ReservedBytes, actual.ModelReservation.ReservedBytes);
                Assert.Equal(managed.ResidentMaterialTextureBytes, native.ResidentMaterialTextureBytes);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (actual.Model is { } mesh)
                {
                    shown++;
                    CompareStreams(native, mesh, UploadStage.ModelMesh, []);
                    CompareStreams(native, actual.Pool!.Value, UploadStage.PoolData.BorrowMesh!, UploadStage.PoolDomain);
                    CompareMaps(device, managed, native);
                }
                observed++;
            });
        Assert.Equal((UploadStage.Frames, UploadStage.DrawnFrames), (observed, shown));
        Assert.InRange(stages[1].PublishedAt, UploadStage.PlainArrives + 1, UploadStage.Frames - UploadStage.DrawnFrames - 1);
        Assert.All(stages, stage => Assert.Equal((1, 1), (stage.ModelReservation.ReleaseCount, stage.ModelReservation.DisposeCount)));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    public void DirectTextureUploadPublishesTheRequestedMipChain(bool oneLevel, int levels)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var scene = new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Native);
        const int side = 4;
        byte[] pixels = new byte[side * side * 4];
        Array.Fill(pixels, (byte)255);

        var texture = scene.LoadTexture(pixels, side, side, oneLevel ? TextureMipPolicy.None : TextureMipPolicy.Full);
        Assert.Equal(1, scene.LiveTextureCount);
        var chain = new byte[Enumerable.Range(0, levels).Sum(level => (side >> level) * (side >> level) * 4)];
        scene.ReadNativeTexture(texture, chain);
        Assert.All(chain, value => Assert.Equal(255, value));

        scene.UnloadTexture(texture);
        Assert.Equal(0, scene.LiveTextureCount);
        CheckValidation(device);
    }

    static void CompareStreams(Scene3D native, MeshHandle mesh, GltfMesh source, byte[] domain)
    {
        Compare(KHAOZ_ASSETS_STREAM_VERTICES, MemoryMarshal.AsBytes(source.Vertices.AsSpan()));
        Compare(KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS, MemoryMarshal.AsBytes(OutlineNormalReference.Build(source.Vertices, source.Indices32).AsSpan()));
        Compare(KHAOZ_ASSETS_STREAM_INDICES, MemoryMarshal.AsBytes(source.Indices.AsSpan()));
        if (domain.Length > 0) Compare(KHAOZ_ASSETS_STREAM_WATER_DOMAIN, domain);

        void Compare(khaoz_assets_stream stream, ReadOnlySpan<byte> expected)
        {
            var actual = new byte[expected.Length];
            native.ReadNativeMesh(mesh, stream, actual);
            Assert.True(expected.SequenceEqual(actual), $"{stream}");
        }
    }

    static void CompareMaps(IGpuDevice device, Scene3D managed, Scene3D native)
    {
        var (expected, actual) = (managed.LoadSurfaceMaps(UploadStage.Maps), native.LoadSurfaceMaps(UploadStage.Maps));
        DecodedImage[] sources = [UploadStage.Maps.Albedo!.Value, UploadStage.Maps.Normal!.Value, UploadStage.Maps.Roughness!.Value, UploadStage.Maps.Emissive!.Value];
        foreach (var (left, right, source) in new[] { expected.Albedo, expected.Normal, expected.Roughness, expected.Emissive }
                     .Zip([actual.Albedo, actual.Normal, actual.Roughness, actual.Emissive], sources))
        {
            byte[] chain = ReadChain(device, managed, left);
            Assert.Equal(chain, ReadChain(device, native, right));
            Assert.Equal(source.Rgba, chain[..source.Rgba.Length]);
        }
        managed.UnloadSurfaceMaps(expected);
        native.UnloadSurfaceMaps(actual);
    }

    static byte[] ReadChain(IGpuDevice device, Scene3D scene, Scene3D.TextureHandle texture)
    {
        const int side = 16, levels = 5;
        if (scene.NativeRendererTokenForTests == 0)
            return [.. Enumerable.Range(0, levels).SelectMany(level =>
                GpuReadback.ToRgbaMip(device, scene.MaterialTextureOf(texture)!, (uint)level, 0, side >> level, side >> level))];
        var chain = new byte[Enumerable.Range(0, levels).Sum(level => (side >> level) * (side >> level) * 4)];
        scene.ReadNativeTexture(texture, chain);
        return chain;
    }

    /// <summary>How often each reservation came back after each step, in one digit per upload.</summary>
    [NativeRendererCandidateTheory]
    [InlineData("model", "untouched", "0 1")]
    [InlineData("model", "midway", "0 1")]
    [InlineData("model", "submitted", "0 1")]
    [InlineData("model", "published", "0 1")]
    [InlineData("model", "read by a list", "0 1")]
    [InlineData("model", "the same twice", "00 00 11")]
    [InlineData("model", "first owner cancelled", "00 00 11")]
    [InlineData("model", "scene closed", "0000 1111")]
    [InlineData("ground", "untouched", "0 1")]
    [InlineData("ground", "midway", "0 1")]
    [InlineData("ground", "submitted", "0 1")]
    [InlineData("ground", "published", "0 1")]
    [InlineData("ground", "read by a list", "0 1")]
    [InlineData("ground", "scene closed", "0000 1111")]
    [InlineData("plants", "untouched", "0 1")]
    [InlineData("plants", "midway", "0 1")]
    [InlineData("plants", "submitted", "0 1")]
    [InlineData("plants", "published", "0 1")]
    [InlineData("plants", "read by a list", "0 1")]
    [InlineData("plants", "a part is gone", "0 1")]
    [InlineData("plants", "scene closed", "0000 1111")]
    public void AnUploadComesBackOnceWhereverItEnds(string payload, string end, string expected)
    {
        using var gpu = OpenCandidate();
        foreach (var renderer in new[] { RendererKind.Managed, RendererKind.Native })
            Assert.Equal((renderer, expected), (renderer, string.Join(' ', EndUploads(gpu.GpuDevice, renderer, payload, end))));
        CheckValidation(gpu.GpuDevice);
    }

    static List<string> EndUploads(IGpuDevice device, RendererKind renderer, string payload, string end)
    {
        var description = GpuTextureDescription.Texture2D(Extent, Extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        using var texture = device.Factory.CreateTexture(description);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        var scene = new Scene3D(device, target.Outputs, renderer: renderer);
        var reservations = new List<NativeUploadReservation>();
        var steps = new List<string>();
        MeshHandle[] parts = payload == "plants" ? [scene.LoadMesh(MeshPrimitives.Cone(.24f, .55f, 7)), scene.LoadMesh(MeshPrimitives.Box(.3f))] : [];
        try
        {
            // The mesh ends here, and the first map is half written, or the layers of the ground or the plants are.
            int half = payload == "ground" ? 9000 : 2500;
            var upload = Begin();
            switch (end)
            {
                case "untouched":
                    Cancel(upload);
                    break;
                case "midway":
                    Assert.Equal(half, Fill(upload, half));
                    Cancel(upload);
                    break;
                case "submitted":
                    upload.Advance(long.MaxValue);
                    Cancel(upload);
                    break;
                case "published":
                    Release(Publish(upload));
                    break;
                case "read by a list":
                    var read = Publish(upload);
                    scene.Begin();
                    if (parts.Length == 0) scene.Draw(scene.ResourceMesh(read), Matrix4x4.Identity);
                    else Assert.NotEqual(0, scene.DrawPreparedFoliage(read, Vector3.Zero, new FoliageRenderSettings { DrawRadius = 30f }, default));
                    scene.PrepareFrame(Extent, Extent);
                    using (GpuRecording.Open(device, commands, end)) scene.RenderInternal(commands, Extent, Extent, target);
                    Assert.Equal(parts.Length != 0, scene.LastFoliageStats.SubmittedPatches != 0);
                    scene.ReleaseResource(read);
                    device.Submit(commands);
                    Settle();
                    break;
                case "a part is gone":
                    upload.Advance(long.MaxValue);
                    device.WaitForIdle();
                    scene.UnloadMesh(parts[1]);
                    Assert.True(upload.Ready);
                    Note();
                    Assert.Throws<ArgumentException>(() => upload.Publish());
                    Settle();
                    parts = [parts[0]];
                    break;
                case "the same twice":
                    var other = Begin();
                    var (first, second) = (Publish(upload), Publish(other));
                    Release(first);
                    AssertMaps();
                    Release(second);
                    break;
                case "first owner cancelled":
                    var heir = Begin();
                    Fill(upload, half);
                    Cancel(upload);
                    var inherited = Publish(heir);
                    AssertMaps();
                    Release(inherited);
                    break;
                default:
                    Fill(Begin(), half);
                    Begin().Advance(long.MaxValue);
                    Publish(Begin());
                    Note();
                    scene.Dispose();
                    Note();
                    return steps;
            }
            Assert.Equal((0, parts.Length, 0), (scene.ResidentMaterialTextureCount, scene.LiveMeshCount, scene.RetiredResourceCount));
            return steps;
        }
        finally { scene.Dispose(); }

        SceneResourceUpload Begin()
        {
            var data = payload switch
            {
                "model" => UploadStage.ModelData,
                "ground" => MapUploadStage.Ground,
                _ => MapUploadStage.Plants(parts[0], parts[1], default),
            };
            reservations.Add(new(scene.MeasureResourceUpload(data)));
            return scene.PrepareResourceUpload(data, reservations[^1]);
        }

        static long Fill(SceneResourceUpload upload, long bytes)
        {
            long written = 0;
            for (long step; written < bytes; written += step) Assert.NotEqual(0, step = upload.Advance(bytes - written));
            return written;
        }

        SceneResourceHandle Publish(SceneResourceUpload upload)
        {
            upload.Advance(long.MaxValue);
            device.WaitForIdle();
            Assert.True(upload.Ready);
            return upload.Publish();
        }

        void Cancel(SceneResourceUpload upload) { Note(); upload.Dispose(); Settle(); }
        void Release(SceneResourceHandle resource) { if (steps.Count == 0) Note(); scene.ReleaseResource(resource); Settle(); }

        void Settle()
        {
            if (steps.Count == 0) Note();
            for (int frame = 0; frame < 3; frame++) { scene.Begin(); device.WaitForIdle(); }
            Note();
        }

        void Note() => steps.Add(string.Concat(reservations.Select(reservation => reservation.ReleaseCount)));

        void AssertMaps()
        {
            var maps = scene.LoadSurfaceMaps(UploadStage.Maps);
            Assert.Equal(UploadStage.Maps.Albedo!.Value.Rgba, ReadChain(device, scene, maps.Albedo)[..1024]);
            Assert.Equal(UploadStage.Maps.Emissive!.Value.Rgba, ReadChain(device, scene, maps.Emissive)[..1024]);
            scene.UnloadSurfaceMaps(maps);
        }
    }

    // A caller can unload a map that its mesh still names. The native renderer then keeps the map for the mesh.
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABorrowedMapKeepsItsReservationUntilItsMeshGoes(bool closeScene)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Extent, Extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var data = UploadStage.ModelData;
        var reservation = new NativeUploadReservation(scene.MeasureResourceUpload(data));
        using var upload = scene.PrepareResourceUpload(data, reservation);
        upload.Advance(long.MaxValue);
        var maps = scene.LoadSurfaceMaps(UploadStage.Maps);
        MeshHandle[] borrowers = [scene.LoadMesh(MeshPrimitives.Box(), maps), scene.LoadMesh(MeshPrimitives.Box(), maps.Albedo)];
        Assert.All(borrowers, mesh => Assert.NotEqual(0ul, scene.NativeResource(mesh).Token));
        scene.UnloadSurfaceMaps(maps);
        upload.Dispose();
        Settle();
        Assert.Equal(0, reservation.ReleaseCount);
        if (closeScene) scene.Dispose();
        else
        {
            scene.UnloadMesh(borrowers[0]);
            Settle();
            Assert.Equal(0, reservation.ReleaseCount);
            scene.UnloadMesh(borrowers[1]);
            Settle();
        }
        Assert.Equal((1, 1), (reservation.ReleaseCount, reservation.DisposeCount));
        CheckValidation(device);

        void Settle()
        {
            for (int frame = 0; frame < 3; frame++) { scene.Begin(); device.WaitForIdle(); }
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("water")]
    [InlineData("hidden roof")]
    [InlineData("focus moved")]
    [InlineData("handles")]
    [InlineData("foliage focus")]
    [InlineData("foliage wind")]
    public void UploadFixturesHoldOnNative(string fixture) => SkinnedFixturePreview.HoldOnNative("upload_" + fixture.Replace(' ', '_'), fixture switch
    {
        "water" => new NativeResourceUploadGpuTests().PublishedWater_OnlyWaterChangesPixelsAndPreservesLookAndDomain,
        "hidden roof" => new NativeMapReadinessTests().HiddenRoof_RealSinkSubmitsShadowWithoutAColourDraw,
        "focus moved" => new NativeMapReadinessTests().NativeSink_FocusSequenceReusesItsPublishedBatch,
        "handles" => new NativeResourceUploadGpuTests().PublishedHandles_DrawRigidMidpointAndFoliageWithoutResourceUpload,
        "foliage focus" => new NativeResourceUploadGpuTests().PublishedFoliage_FocusUniformsChangeWithoutPreparationOrUpload,
        "foliage wind" => new NativeResourceUploadGpuTests().PublishedFoliage_WindChangesWithoutFocusOrTimeChanges,
        _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
    }, output);
}
