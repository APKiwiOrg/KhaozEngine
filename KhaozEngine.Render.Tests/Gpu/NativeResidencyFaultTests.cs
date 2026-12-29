using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed unsafe partial class NativeResidencyFaultTests
{
    const byte DelayImageFailure = 110, DelayDescriptorFailure = 111, DelayBufferFailure = 114, FailTwoImages = 120, DelaySamplerFailure = 121, DelaySubmissionFailure = 122;
    // Two of these end inside a map, so its rows are written in more than one call.
    const long Step = 1700;

    [StructLayout(LayoutKind.Sequential)]
    struct Creations { internal uint Images, Buffers, DescriptorSets, Pipelines; }

    [StructLayout(LayoutKind.Sequential)]
    struct LiveObjects { internal uint Images, DescriptorSets; }

    /// <summary>The device with the fixture loader in front of it, which refuses what it is told to and counts what lives.</summary>
    sealed class FaultyDevice : IDisposable
    {
        readonly nint _fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        readonly GpuDeviceContext _gpu = NativeRendererParityTests.OpenCandidate();

        internal CppGpuDevice Device => Assert.IsType<CppGpuDevice>(_gpu.GpuDevice);

        internal void Control(byte command) =>
            ((delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_control"))(command);

        /// <summary>The images, buffers, descriptor sets and submissions asked for so far.</summary>
        internal uint[] Requests()
        {
            Creations created = default;
            ((delegate* unmanaged[Cdecl]<Creations*, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_creations"))(&created);
            return [created.Images, created.Buffers, created.DescriptorSets, Count("gpu_fixture_count_submissions")];
        }

        uint Count(string export) => ((delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(_fixture, export))();

        internal void ResetUploadBlocks() => UploadBlocks.Reset(Device);

        internal (uint Images, uint Buffers, uint Sets, uint Samplers) Live()
        {
            LiveObjects live = default;
            ((delegate* unmanaged[Cdecl]<LiveObjects*, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_live_objects"))(&live);
            return (live.Images, Count("gpu_fixture_count_live_buffers"), live.DescriptorSets, Count("gpu_fixture_count_live_samplers"));
        }

        public void Dispose()
        {
            _gpu.Dispose();
            NativeLibrary.Free(_fixture);
        }
    }

    /// <summary>One scene that uploads the same input again and again.</summary>
    sealed class Uploads(FaultyDevice faulty, RendererKind renderer) : IDisposable
    {
        readonly IGpuTexture _texture = faulty.Device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        IGpuFramebuffer? _target;
        Scene3D? _scene;
        (MeshHandle Bush, MeshHandle Card)? _parts;

        internal Scene3D Scene => _scene ??= new(faulty.Device, (_target = faulty.Device.Factory.CreateFramebuffer(null, _texture)).Outputs, renderer: renderer);
        internal List<NativeUploadReservation> Reservations { get; } = [];
        internal NativeUploadReservation Reservation => Reservations[^1];

        /// <summary>The meshes that the plants of an input stand on, which stay loaded.</summary>
        (MeshHandle Bush, MeshHandle Card) Parts => _parts ??= (Scene.LoadMesh(MeshPrimitives.Cone(.24f, .55f, 7)), Scene.LoadMesh(MeshPrimitives.Box(.3f)));

        internal SceneUploadData Input(string name) => name switch
        {
            "model" => UploadStage.ModelData,
            "twin" => new(UploadStage.ModelMesh, UploadStage.MapsOf("twin"), null, default),
            "pool" => UploadStage.PoolData,
            "ground" => MapUploadStage.Ground,
            "plants" => MapUploadStage.Plants(Parts.Bush, Parts.Card, default),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        internal SceneResourceUpload Begin(SceneUploadData data)
        {
            Reservations.Add(new(Scene.MeasureResourceUpload(data)));
            return Scene.PrepareResourceUpload(data, Reservation);
        }

        internal SceneResourceHandle Load(SceneUploadData data)
        {
            using var upload = Begin(data);
            while (upload.Advance(Step) > 0) { }
            faulty.Device.WaitForIdle();
            Assert.True(upload.Ready);
            return upload.Publish();
        }

        internal void Settle()
        {
            for (int frame = 0; frame < 3; frame++) { Scene.Begin(); faulty.Device.WaitForIdle(); }
        }

        /// <summary>Submits a frame that the fixture lets finish only once something waits for the device.</summary>
        internal void Submit(IGpuCommandList commands, IGpuFence finished, Action draw)
        {
            var (width, height) = ((int)_texture.Width, (int)_texture.Height);
            Scene.Begin();
            draw();
            Scene.PrepareFrame(width, height);
            using (GpuRecording.Open(faulty.Device, commands, nameof(NativeResidencyFaultTests)))
                Scene.RenderInternal(commands, width, height, _target!);
            faulty.Device.Submit(commands, finished);
        }

        /// <summary>The picture of a frame with an uploaded mesh or its plants alone in it, or with nothing.</summary>
        internal byte[] Picture(SceneResourceHandle? drawn)
        {
            Scene.Camera.Frame(Vector3.Zero, new Vector3(6f, 3f, 6f));
            using var commands = faulty.Device.Factory.CreateCommandList();
            using var finished = faulty.Device.Factory.CreateFence();
            Submit(commands, finished, () =>
            {
                if (drawn is not { } resource) return;
                if (Scene.ResourceOf(resource).PublishedFoliage is null) Scene.Draw(Scene.ResourceMesh(resource), Matrix4x4.Identity);
                else Scene.DrawPreparedFoliage(resource, Vector3.Zero, new() { DrawRadius = 20f, DistantDensity = 1f }, default);
            });
            Settle();
            return WindowPixels.ReadTarget(faulty.Device, _texture);
        }

        public void Dispose()
        {
            _scene?.Dispose();
            _target?.Dispose();
            _texture.Dispose();
        }
    }

    // Native gives every mesh a material of its own, and that takes one set. It keeps the samplers it has seen.
    [NativeRendererFaultTheory]
    [InlineData("model", 4, 4, 1, 3, 0)]
    [InlineData("pool", 0, 4, 1, 0, 0)]
    [InlineData("ground", 1, 4, 1, 1, 1)]
    [InlineData("plants", 0, 2, 1, 1, 0)]
    public void AnAdmittedPayloadIsOnTheDeviceOnce(string input, uint images, uint buffers, uint sets, uint managedSets, uint managedSamplers)
    {
        foreach (var renderer in new[] { RendererKind.Managed, RendererKind.Native })
        {
            using var faulty = new FaultyDevice();
            using (var uploads = new Uploads(faulty, renderer))
            {
                var data = uploads.Input(input);
                uploads.Scene.ReleaseResource(uploads.Load(data));
                uploads.Settle();
                var idle = faulty.Live();
                var held = uploads.Load(data);
                uploads.Settle();
                var live = faulty.Live();
                Assert.Equal((renderer, images, buffers, renderer == RendererKind.Managed ? managedSets : sets, renderer == RendererKind.Managed ? managedSamplers : 0),
                    (renderer, live.Images - idle.Images, live.Buffers - idle.Buffers, live.Sets - idle.Sets, live.Samplers - idle.Samplers));
                uploads.Scene.ReleaseResource(held);
                uploads.Settle();
                Assert.Equal(idle, faulty.Live());
            }
            NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
        }
    }

    // What an upload asks of the device in every phase is refused once: its images, its buffers and those that carry
    // its ranges, the sets of its material, and the submissions of its ranges and chains. What stood before draws the
    // same picture after every refusal, and so does the retry in its place.
    [NativeRendererFaultTheory]
    [InlineData("model", 0, DelayImageFailure)]
    [InlineData("model", 1, DelayBufferFailure)]
    [InlineData("model", 2, DelayDescriptorFailure)]
    [InlineData("model", 3, DelaySubmissionFailure)]
    [InlineData("ground", 0, DelayImageFailure)]
    [InlineData("ground", 1, DelayBufferFailure)]
    [InlineData("ground", 2, DelayDescriptorFailure)]
    [InlineData("ground", 3, DelaySubmissionFailure)]
    [InlineData("plants", 1, DelayBufferFailure)]
    [InlineData("plants", 2, DelayDescriptorFailure)]
    [InlineData("plants", 3, DelaySubmissionFailure)]
    public void ARefusedUploadLeavesNothingAndItsRetryPublishes(string input, int kind, byte fault)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        {
            var data = uploads.Input(input);
            // A model beside one with the same maps would ask for no image.
            var standing = uploads.Load(input == "model" ? uploads.Input("twin") : data);
            byte[] picture = uploads.Picture(standing);
            Assert.NotEqual(uploads.Picture(null), picture);
            int meshes = uploads.Scene.LiveMeshCount, textures = uploads.Scene.ResidentMaterialTextureCount;
            uint requests = 0;
            // The first upload also creates what later ones share, so the second one is counted.
            for (int warm = 0; warm < 2; warm++)
            {
                uint before = faulty.Requests()[kind];
                var loaded = uploads.Load(data);
                requests = faulty.Requests()[kind] - before;
                Assert.Equal(picture, uploads.Picture(loaded));
                uploads.Scene.ReleaseResource(loaded);
                uploads.Settle();
            }
            var idle = faulty.Live();
            Assert.True(requests > 0);
            for (uint request = 1; request <= requests; request++)
            {
                for (uint i = 0; i < request; i++) faulty.Control(fault);
                var refusal = Assert.Throws<NativeRendererException>(() => uploads.Load(data));
                Assert.Equal(NativeRendererRefusal.AssetGpuFailure, refusal.Reason);
                uploads.Settle();
                Assert.Equal((1, 1), (uploads.Reservation.ReleaseCount, uploads.Reservation.DisposeCount));
                Assert.Equal((meshes, textures), (uploads.Scene.LiveMeshCount, uploads.Scene.ResidentMaterialTextureCount));
                // The device lets go of the transfer memory that a refused submission carried, until the retry asks again.
                var left = faulty.Live();
                Assert.Equal((idle.Images, idle.Sets, idle.Samplers), (left.Images, left.Sets, left.Samplers));
                Assert.InRange(left.Buffers, 0u, idle.Buffers);
                Assert.Equal(picture, uploads.Picture(standing));

                var retried = uploads.Load(data);
                Assert.NotEqual(0ul, uploads.Scene.ResourceOf(retried).PublishedFoliage?.NativeToken
                    ?? uploads.Scene.NativeResource(uploads.Scene.ResourceMesh(retried)).Token);
                Assert.Equal(picture, uploads.Picture(retried));
                uploads.Scene.ReleaseResource(retried);
                uploads.Settle();
                // A small upload finds other transfer memory and asks for none.
                var after = faulty.Live();
                Assert.InRange(after.Buffers, input == "plants" ? left.Buffers : idle.Buffers, idle.Buffers);
                Assert.Equal(idle with { Buffers = after.Buffers }, after);
                idle = after;
            }
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // An image this large asks for memory of its own first and for a place in a block after a refusal.
    [NativeRendererFaultTheory]
    [InlineData(1024)]
    public void ALargeArrayTakesTheSecondPlaceAndIsRefusedWithoutOne(int side)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        {
            var layers = Enumerable.Range(0, 4).Select(layer => new TileGroundLayerImage { AlbedoRgba = new byte[side * side * 4], TilesPerMetre = 1f }).ToArray();
            var data = new SceneUploadData(MapUploadStage.Ground.Mesh, null, null, default, new SceneGroundMaterialData(side, side, layers));
            uploads.Begin(data).Dispose();
            uploads.Settle();
            var idle = faulty.Live();
            foreach (var (fault, attempts) in new (byte?, uint)[] { (null, 1), (DelayImageFailure, 2), (FailTwoImages, 2) })
            {
                uint before = faulty.Requests()[0];
                if (fault is { } armed) faulty.Control(armed);
                if (fault == FailTwoImages)
                    Assert.Equal(NativeRendererRefusal.AssetGpuFailure, Assert.Throws<NativeRendererException>(() => uploads.Begin(data)).Reason);
                else
                    using (uploads.Begin(data)) Assert.Equal(idle.Images + 1, faulty.Live().Images);
                Assert.Equal(attempts, faulty.Requests()[0] - before);
                uploads.Settle();
                Assert.Equal((1, 1), (uploads.Reservation.ReleaseCount, uploads.Reservation.DisposeCount));
                Assert.Equal(idle, faulty.Live());
            }
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // Every stream of a ground and of its plants is cut somewhere, and so is each phase after the last byte.
    [NativeRendererFaultTheory]
    [InlineData("ground", 1511)]
    [InlineData("plants", 487)]
    public void AMapUploadLeavesNothingWhereverItIsCancelled(string input, int step)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        {
            var data = uploads.Input(input);
            uploads.Scene.ReleaseResource(uploads.Load(data));
            // The other kind stays half written beside it.
            using var beside = uploads.Begin(uploads.Input(input == "ground" ? "plants" : "ground"));
            beside.Advance(step);
            uploads.Settle();
            var idle = faulty.Live();
            bool whole = false;
            for (int written = step; !whole; written += step)
            {
                var upload = uploads.Begin(data);
                long left = written;
                for (long wrote = 1; left > 0 && wrote > 0; left -= wrote) wrote = upload.Advance(left);
                whole = left > 0;
                Assert.NotEqual(idle, faulty.Live());
                upload.Dispose();
                uploads.Settle();
                Assert.Equal((1, 1), (uploads.Reservation.ReleaseCount, uploads.Reservation.DisposeCount));
                Assert.Equal(idle, faulty.Live());
            }
            var ready = uploads.Begin(data);
            ready.Advance(long.MaxValue);
            faulty.Device.WaitForIdle();
            Assert.True(ready.Ready);
            ready.Dispose();
            uploads.Settle();
            Assert.Equal((1, idle), (uploads.Reservation.ReleaseCount, faulty.Live()));
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // Native keeps one sampler for each sampling it has seen, so only the first ground of a sampling asks for one.
    [NativeRendererFaultTheory]
    [InlineData(3)]
    public void ARefusedGroundSamplerLeavesNothingAndItsRetryPublishes(int mipLodBias)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        {
            uploads.Scene.ReleaseResource(uploads.Load(MapUploadStage.Ground));
            uploads.Settle();
            var idle = faulty.Live();
            var ground = MapUploadStage.Ground.GroundMaterial!;
            var data = new SceneUploadData(MapUploadStage.Ground.Mesh, null, null, default, new SceneGroundMaterialData(ground.Width, ground.Height,
                ground.Layers, ground.BaseSpecularStrength, new TerrainSamplerConfig(GpuSamplerFilter.MinLinearMagLinearMipLinear, 1, mipLodBias)));
            faulty.Control(DelaySamplerFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure, Assert.Throws<NativeRendererException>(() => uploads.Load(data)).Reason);
            uploads.Settle();
            Assert.Equal((1, 0), (uploads.Reservation.ReleaseCount, uploads.Scene.LiveMeshCount));
            Assert.Equal(idle, faulty.Live());

            uploads.Scene.ReleaseResource(uploads.Load(data));
            uploads.Settle();
            Assert.Equal(idle with { Samplers = idle.Samplers + 1 }, faulty.Live());
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // No view follows the release, so nothing that only a later record drops may hold what the reservations give back.
    [NativeRendererFaultTheory]
    [InlineData(5)]
    public void WhatAFrameDrewGivesItsMemoryBackWithItsReservation(uint images)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        using (var commands = faulty.Device.Factory.CreateCommandList())
        {
            var scene = uploads.Scene;
            scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            var settings = new FoliageRenderSettings { DrawRadius = 20f, DistantDensity = 1f };
            var bush = scene.LoadMesh(MeshPrimitives.Cone(.24f, .55f, 7));
            // The first map makes what every frame needs. The second one draws no pool, so none is left over for the third.
            Visit();
            Visit(pool: false);
            var idle = faulty.Live();
            Assert.Equal(idle.Images + images, Visit());
            Assert.Equal(idle, faulty.Live());
            Assert.All(uploads.Reservations, reservation => Assert.Equal((1, 1), (reservation.ReleaseCount, reservation.DisposeCount)));

            // Draws ground, water, placed plants and anchored ones, releases them all and returns the images that stood.
            uint Visit(bool pool = true)
            {
                SceneResourceHandle? water = pool ? uploads.Load(UploadStage.PoolData) : null;
                var (part, ground) = (uploads.Load(UploadStage.ModelData), uploads.Load(MapUploadStage.Ground));
                var mesh = scene.ResourceMesh(part);
                var anchored = uploads.Load(MapUploadStage.Plants(bush, mesh, default));
                var placed = scene.CreateFoliageBatch([new(mesh, Matrix4x4.Identity, 0f, CastsShadows: true)]);
                // The first of these only asks for the atlas of the lamp.
                int cast = 0;
                for (int view = 0; view < 2; view++)
                {
                    using var finished = faulty.Device.Factory.CreateFence();
                    uploads.Submit(commands, finished, () =>
                    {
                        scene.Draw(scene.ResourceMesh(ground), Matrix4x4.CreateTranslation(0f, -1f, 0f));
                        scene.AddLight(new Vector3(.4f, 1.6f, .8f), Color.White, 8f, 1.4f, LightShadow.Static(1));
                        scene.DrawFoliage(placed, Vector3.Zero, settings);
                        scene.DrawPreparedFoliage(anchored, Vector3.Zero, settings, default);
                        if (water is { } drawn) scene.DrawWater(new WaterSurfaceMesh(scene.ResourceMesh(drawn), default, Matrix4x4.Identity, new WaterLook()));
                    });
                    Assert.True(scene.FoliageShadowDrawCalls > 0);
                    cast += scene.FoliagePointShadowDrawCalls;
                    uploads.Settle();
                }
                Assert.True(cast > 0);
                uint stood = faulty.Live().Images;
                placed.Dispose();
                foreach (var resource in new[] { anchored, ground, part }) scene.ReleaseResource(resource);
                if (water is { } released) scene.ReleaseResource(released);
                uploads.Settle();
                return stood;
            }
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // The fixture lets the frame finish at the first wait for the device, so its fence tells whether there was one.
    [NativeRendererFaultTheory]
    [InlineData("skin")]
    [InlineData("texture")]
    [InlineData("upload")]
    [InlineData("burst")]
    public void AnUnloadWaitsForNoDeviceAndFreesBehindItsLastFrame(string unloaded)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        using (var commands = faulty.Device.Factory.CreateCommandList())
        {
            var scene = uploads.Scene;
            var tube = SkinnedMeshBuilder.BuildTube(.25f, 1.4f, 8, 4, 2, Axis.Y);
            // The first round makes what every frame needs.
            for (int round = 0; round < 2; round++)
            {
                uploads.Settle();
                var idle = faulty.Live();
                var loads = Enumerable.Range(0, unloaded == "burst" ? 9 : 1).Select(i => Load(unloaded == "burst" ? i % 3 : Kind(unloaded))).ToArray();
                uploads.Settle();
                using var finished = faulty.Device.Factory.CreateFence();
                uploads.Submit(commands, finished, () => { foreach (var (draw, _) in loads) draw(); });
                var drawn = faulty.Live();
                foreach (var (_, unload) in loads) unload();
                for (int frame = 0; frame < 3; frame++) scene.Begin();
                Assert.False(finished.Signaled);
                if (round > 0)
                {
                    Assert.NotEqual(idle, drawn);
                    Assert.Equal(drawn, faulty.Live());
                }
                uploads.Settle();
                Assert.True(finished.Signaled);
                if (round > 0) Assert.Equal(idle, faulty.Live());
            }

            static int Kind(string name) => name switch { "skin" => 0, "texture" => 1, _ => 2 };

            (Action Draw, Action Unload) Load(int kind)
            {
                switch (kind)
                {
                    case 0:
                        var skin = scene.LoadSkinnedMesh(tube);
                        return (() => scene.DrawSkinned(skin, tube.RestPose, Matrix4x4.Identity, Color.White), () => scene.UnloadSkinnedMesh(skin));
                    case 1:
                        var texture = scene.LoadTexture(UploadStage.Maps.Albedo!.Value.Rgba, 16, 16);
                        var mesh = scene.LoadMesh(MeshPrimitives.Box(), texture);
                        return (() => scene.Draw(mesh, Matrix4x4.Identity), () => { scene.UnloadMesh(mesh); scene.UnloadTexture(texture); });
                    default:
                        var resource = uploads.Load(UploadStage.ModelData);
                        return (() => scene.Draw(scene.ResourceMesh(resource), Matrix4x4.Identity), () => scene.ReleaseResource(resource));
                }
            }
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }
}
