using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeShadowAtlasFaultTests
{
    const byte DelayImageFailure = 110;
    const byte DelayBufferFailure = 114;
    const byte DelaySamplerFailure = 121;

    [StructLayout(LayoutKind.Sequential)]
    struct FixtureCreations { internal uint Images, Buffers, DescriptorSets, Pipelines; }

    [StructLayout(LayoutKind.Sequential)]
    struct FixtureLiveObjects { internal uint Images, DescriptorSets; }

    [NativeRendererFaultTheory]
    [InlineData("load", 2, false, true)]
    [InlineData("view", 1, false, false)]
    [InlineData("displaced view", 2, false, false)]
    [InlineData("prop", 13, true, true)]
    [InlineData("ground", 4, true, true)]
    [InlineData("splat", 4, true, true)]
    public unsafe void ARefusedLoadLeavesNothingBehindAndLoadsOnARetry(string load, int buffers, bool images, bool descriptors)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            var count = (delegate* unmanaged[Cdecl]<FixtureCreations*, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_count_creations");
            var countObjects = (delegate* unmanaged[Cdecl]<FixtureLiveObjects*, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_count_live_objects");
            var countBuffers = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(fixture, "gpu_fixture_count_live_buffers");
            var countSamplers = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(fixture, "gpu_fixture_count_live_samplers");
            using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
            var tube = SkinnedMeshBuilder.BuildTube(.22f, 1.5f, 6, 4, 3, Axis.Y);
            var positions = tube.Vertices.Select(vertex => vertex.Position * 1.1f).ToArray();
            var source = scene.LoadSkinnedMesh(tube);

            // The first load also creates what later ones share, so the second one is counted.
            FixtureCreations before = default, after = default;
            for (int warm = 0; warm < 2; warm++)
            {
                count(&before);
                Unload(Load());
                count(&after);
                Drain();
            }
            int live = LiveMeshes();
            var idle = LiveObjects();
            var held = Load();
            Drain();
            Assert.Equal(buffers, LiveObjects().Buffers - idle.Buffers);
            Unload(held);
            Drain();
            Assert.Equal(idle, LiveObjects());
            uint imageRequests = after.Images - before.Images;
            uint bufferRequests = after.Buffers - before.Buffers;
            uint descriptorRequests = after.DescriptorSets - before.DescriptorSets;
            Assert.Equal(images, imageRequests > 0);
            Assert.True(bufferRequests > 0);
            Assert.Equal(descriptors, descriptorRequests > 0);
            foreach (var (fault, creations) in new[]
                     {
                         (DelayImageFailure, imageRequests),
                         (DelayBufferFailure, bufferRequests),
                         (DelayDescriptorFailure, descriptorRequests),
                     })
                for (uint creation = 1; creation <= creations; creation++)
                {
                    for (uint i = 0; i < creation; i++) control(fault);
                    var refusal = Assert.Throws<NativeRendererException>(() => Load());
                    Assert.Equal(NativeRendererRefusal.AssetGpuFailure, refusal.Reason);
                    Drain();
                    Assert.Equal((live, 0, 0), (LiveMeshes(), scene.ResidentMaterialTextureCount, scene.LiveTileGroundMaterialCount + scene.LiveSplatMaterialCount));
                    Assert.Equal(idle, LiveObjects());
                    var retried = Load();
                    if (held is SkinnedMeshHandle previous && retried is SkinnedMeshHandle current)
                        Assert.Equal((previous.Index, previous.Generation + 1), (current.Index, current.Generation));
                    held = retried;
                    Assert.All(Resources(retried), resource => Assert.NotEqual(0ul, resource.Token));
                    Unload(retried);
                    Drain();
                }
            if (load == "splat") RefuseItsSampler();
            scene.UnloadSkinnedMesh(source);
            Drain();
            Assert.Equal(0, scene.RetiredResourceCount);

            object Load() => load switch
            {
                "prop" => scene.LoadProp(PropStage.Parts()),
                "ground" => LoadGround(),
                "splat" => LoadSplat(null),
                "load" => scene.LoadSkinnedMesh(tube),
                "view" => scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6)),
                _ => scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6), positions),
            };

            (Scene3D.TileGroundMaterialHandle, MeshHandle) LoadGround()
            {
                var material = TileGroundSamples.LoadReliefSet(scene);
                try { return (material, scene.LoadMesh(TileGroundSamples.HexPatch(), material)); }
                catch
                {
                    scene.UnloadTileGroundMaterial(material);
                    throw;
                }
            }

            (Scene3D.SplatMaterialHandle, MeshHandle) LoadSplat(TerrainSamplerConfig? sampler)
            {
                var material = SplatSamples.LoadSet(scene, sampler);
                try { return (material, scene.LoadMesh(SplatSamples.Chunk(.5f), material)); }
                catch
                {
                    scene.UnloadSplatMaterial(material);
                    throw;
                }
            }

            void RefuseItsSampler()
            {
                var sampling = new TerrainSamplerConfig(GpuSamplerFilter.MinLinearMagLinearMipLinear, 1, 3);
                control(DelaySamplerFailure);
                var refusal = Assert.IsType<NativeRendererException>(Record.Exception(() => LoadSplat(sampling)));
                Assert.Equal(NativeRendererRefusal.AssetGpuFailure, refusal.Reason);
                Drain();
                Assert.Equal((live, 0), (LiveMeshes(), scene.LiveSplatMaterialCount));
                Assert.Equal(idle, LiveObjects());
                Unload(LoadSplat(sampling));
                Drain();
                Assert.Equal(idle with { Samplers = idle.Samplers + 1 }, LiveObjects());
            }

            void Unload(object loaded)
            {
                switch (loaded)
                {
                    case Scene3D.PropHandle prop:
                        scene.UnloadProp(prop);
                        break;
                    case (Scene3D.TileGroundMaterialHandle material, MeshHandle mesh):
                        scene.UnloadMesh(mesh);
                        scene.UnloadTileGroundMaterial(material);
                        break;
                    case (Scene3D.SplatMaterialHandle material, MeshHandle mesh):
                        scene.UnloadMesh(mesh);
                        scene.UnloadSplatMaterial(material);
                        break;
                    default:
                        scene.UnloadSkinnedMesh((SkinnedMeshHandle)loaded);
                        break;
                }
            }

            IEnumerable<NativeMeshResource> Resources(object loaded) => loaded switch
            {
                Scene3D.PropHandle prop => prop.Parts.Select(scene.NativeResource),
                (Scene3D.TileGroundMaterialHandle, MeshHandle mesh) => [scene.NativeResource(mesh)],
                (Scene3D.SplatMaterialHandle, MeshHandle mesh) => [scene.NativeResource(mesh)],
                _ => [scene.NativeResource((SkinnedMeshHandle)loaded)],
            };

            int LiveMeshes() => scene.LiveSkinnedMeshCount + scene.LiveMeshCount;

            (int Images, int DescriptorSets, int Buffers, int Samplers) LiveObjects()
            {
                FixtureLiveObjects objects = default;
                countObjects(&objects);
                return ((int)objects.Images, (int)objects.DescriptorSets, (int)countBuffers(), (int)countSamplers());
            }

            void Drain()
            {
                for (int frame = 0; frame < 3; frame++)
                {
                    scene.Begin();
                    device.WaitForIdle();
                }
                UploadBlocks.Reset(device);
            }
        }
        finally { NativeLibrary.Free(fixture); }
        NativeShadowAssetAbiTests.CheckValidation(device);
    }
}
