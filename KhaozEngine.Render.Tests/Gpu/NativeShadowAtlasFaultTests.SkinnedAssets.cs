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

    [StructLayout(LayoutKind.Sequential)]
    struct FixtureCreations { internal uint Images, Buffers, DescriptorSets, Pipelines; }

    [StructLayout(LayoutKind.Sequential)]
    struct FixtureLiveObjects { internal uint Images, DescriptorSets; }

    // Every image, buffer and descriptor set a load asks for is refused once. The last of each kind is a native one.
    [NativeRendererFaultTheory]
    // The managed and the native copy each hold an index buffer, and vertices unless the view shares its source's.
    [InlineData("load", 4)]
    [InlineData("view", 2)]
    [InlineData("displaced view", 4)]
    // Each of the four parts takes three buffers per renderer, and the glow of one takes another two.
    [InlineData("prop", 26)]
    public unsafe void ARefusedLoadLeavesNothingBehindAndLoadsOnARetry(string load, int buffers)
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
            uint images = after.Images - before.Images, sets = after.DescriptorSets - before.DescriptorSets;
            Assert.Equal((load == "prop", !load.EndsWith("view", StringComparison.Ordinal)), (images != 0, sets != 0));
            foreach (var (fault, creations) in new[] { (DelayImageFailure, images),
                         (DelayBufferFailure, after.Buffers - before.Buffers), (DelayDescriptorFailure, sets) })
            {
                NativeRendererException? last = null;
                for (int creation = 1; creation <= creations; creation++)
                {
                    for (int i = 0; i < creation; i++) control(fault);
                    last = Record.Exception(() => Load()) as NativeRendererException;
                    Drain();
                    Assert.Equal((live, 0), (LiveMeshes(), scene.ResidentMaterialTextureCount));
                    Assert.Equal(idle, LiveObjects());
                    var retried = Load();
                    Assert.All(Resources(retried), resource => Assert.NotEqual(0ul, resource.Token));
                    Unload(retried);
                    Drain();
                }
                if (creations != 0) Assert.Equal(NativeRendererRefusal.AssetGpuFailure, last?.Reason);
            }
            scene.UnloadSkinnedMesh(source);
            Drain();
            Assert.Equal(0, scene.RetiredResourceCount);

            object Load() => load switch
            {
                "prop" => scene.LoadProp(PropStage.Parts()),
                "load" => scene.LoadSkinnedMesh(tube),
                "view" => scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6)),
                _ => scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6), positions),
            };

            void Unload(object loaded)
            {
                if (loaded is Scene3D.PropHandle prop) scene.UnloadProp(prop);
                else scene.UnloadSkinnedMesh((SkinnedMeshHandle)loaded);
            }

            IEnumerable<NativeMeshResource> Resources(object loaded) => loaded is Scene3D.PropHandle prop
                ? prop.Parts.Select(scene.NativeResource) : [scene.NativeResource((SkinnedMeshHandle)loaded)];

            int LiveMeshes() => scene.LiveSkinnedMeshCount + scene.LiveMeshCount;

            (int Images, int DescriptorSets, int Buffers) LiveObjects()
            {
                FixtureLiveObjects objects = default;
                countObjects(&objects);
                return ((int)objects.Images, (int)objects.DescriptorSets, (int)countBuffers());
            }

            void Drain()
            {
                for (int frame = 0; frame < 3; frame++)
                {
                    scene.Begin();
                    device.WaitForIdle();
                }
            }
        }
        finally { NativeLibrary.Free(fixture); }
        NativeShadowAssetAbiTests.CheckValidation(device);
    }
}
