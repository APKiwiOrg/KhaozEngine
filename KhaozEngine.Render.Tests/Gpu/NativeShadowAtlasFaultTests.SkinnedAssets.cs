using System;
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
    const byte DelayBufferFailure = 114;

    [StructLayout(LayoutKind.Sequential)]
    struct FixtureCreations { internal uint Images, Buffers, DescriptorSets, Pipelines; }

    // Every buffer and descriptor set a load asks for is refused once. The last ones belong to the native mesh.
    [NativeRendererFaultTheory]
    [InlineData("load")]
    [InlineData("view")]
    [InlineData("displaced view")]
    public unsafe void ARefusedSkinnedLoadLeavesNothingBehindAndLoadsOnARetry(string load)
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
            using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
            var tube = SkinnedMeshBuilder.BuildTube(.22f, 1.5f, 6, 4, 3, Axis.Y);
            var positions = tube.Vertices.Select(vertex => vertex.Position * 1.1f).ToArray();
            var source = scene.LoadSkinnedMesh(tube);

            // The first load also creates what later ones share, so the second one is counted.
            FixtureCreations before = default, after = default;
            for (int warm = 0; warm < 2; warm++)
            {
                count(&before);
                scene.UnloadSkinnedMesh(Load());
                count(&after);
                Drain();
            }
            int live = scene.LiveSkinnedMeshCount;
            foreach (var (fault, creations) in new[] { (DelayBufferFailure, after.Buffers - before.Buffers),
                         (DelayDescriptorFailure, after.DescriptorSets - before.DescriptorSets) })
            {
                NativeRendererException? last = null;
                for (int creation = 1; creation <= creations; creation++)
                {
                    for (int i = 0; i < creation; i++) control(fault);
                    last = Record.Exception(() => Load()) as NativeRendererException;
                    Drain();
                    Assert.Equal(live, scene.LiveSkinnedMeshCount);
                    var retried = Load();
                    Assert.Equal(NativeResourceGap.None, scene.NativeResource(retried).Gap);
                    scene.UnloadSkinnedMesh(retried);
                    Drain();
                }
                if (creations != 0) Assert.Equal(NativeRendererRefusal.AssetGpuFailure, last?.Reason);
                else Assert.Equal("view", load.Split(' ')[^1]);
            }
            scene.UnloadSkinnedMesh(source);
            Drain();
            Assert.Equal(0, scene.RetiredResourceCount);

            SkinnedMeshHandle Load() => load switch
            {
                "load" => scene.LoadSkinnedMesh(tube),
                "view" => scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6)),
                _ => scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6), positions),
            };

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
