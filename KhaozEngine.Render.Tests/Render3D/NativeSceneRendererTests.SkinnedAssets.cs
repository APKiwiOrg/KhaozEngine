using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanSceneMirrorsSkinnedMeshesAndTheirViews()
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        AssertSkinnedMirroring(device);
    }

    [MetalCandidateFact]
    public void MetalSceneMirrorsSkinnedMeshesAndTheirViews()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        AssertSkinnedMirroring(device);
    }

    static void AssertSkinnedMirroring(IGpuDevice device)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        ulong renderer = scene.NativeRendererTokenForTests;
        byte[] pixels = [255, 255, 255, 255];
        var tube = SkinnedMeshBuilder.BuildTube(.22f, 1.5f, 6, 4, 3, Axis.Y);
        var positions = tube.Vertices.Select(vertex => vertex.Position + Vector3.UnitX).ToArray();
        var albedo = scene.LoadTexture(pixels, 1, 1, TextureMipPolicy.None);

        var source = scene.LoadSkinnedMesh(tube, albedo);
        var view = scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(0, 6));
        var displaced = scene.CreateSkinnedMeshView(source, tube.Indices32.AsSpan(3, 9), positions);
        SkinnedMeshHandle[] handles = [source, view, displaced];
        ulong[] tokens = [.. handles.Select(handle => scene.NativeResource(handle).Token)];
        Assert.DoesNotContain(0ul, tokens);
        Assert.Equal(3, tokens.Distinct().Count());

        var atlas = scene.LoadTexture(pixels, 1, 1, TextureMipPolicy.AtlasGrid(1, 1));
        var withAtlas = scene.LoadSkinnedMesh(tube, atlas);
        var withAtlasView = scene.CreateSkinnedMeshView(withAtlas, tube.Indices32.AsSpan(0, 3));
        Assert.NotEqual(0ul, scene.NativeResource(withAtlas).Token);
        Assert.NotEqual(0ul, scene.NativeResource(withAtlasView).Token);
        scene.UnloadSkinnedMesh(withAtlasView);
        scene.UnloadSkinnedMesh(withAtlas);

        // A source with live views stays whole, and so does one unloaded from another thread.
        Assert.Throws<SkinnedMeshViewArgumentException>(() => scene.UnloadSkinnedMesh(source));
        Assert.Equal(tokens[0], scene.NativeResource(source).Token);
        scene.Begin();
        scene.UnloadSkinnedMesh(displaced);
        Assert.Equal(tokens[2], scene.NativeResource(displaced).Token);
        scene.Begin();
        Assert.Equal(NativeResourceGap.StaleMesh, scene.NativeResource(displaced).Gap);

        scene.UnloadSkinnedMesh(view);
        AssertWrongThread(() => scene.UnloadSkinnedMesh(source));
        Assert.Equal(tokens[1], scene.NativeResource(view).Token);
        Assert.Equal(tokens[0], scene.NativeResource(source).Token);

        scene.UnloadTexture(albedo);
        Assert.Equal(NativeResourceGap.Texture, scene.NativeResource(source).Gap);
        Assert.Equal(NativeResourceGap.Texture, scene.NativeResource(view).Gap);
        scene.UnloadSkinnedMesh(source);
        var replacement = scene.LoadSkinnedMesh(tube);
        Assert.Equal(NativeResourceGap.StaleMesh, scene.NativeResource(source).Gap);
        Assert.NotEqual(0ul, scene.NativeResource(replacement).Token);

        // The retired view, its source, the shared material and the texture leave in an order native accepts.
        for (int frame = 0; frame < 3; frame++)
        {
            scene.Begin();
            device.WaitForIdle();
        }
        Assert.Equal(0, scene.RetiredResourceCount);
        foreach (ulong token in tokens)
            AssertStaleRelease(renderer, device.Backend, token, NativeRendererAssetKind.SkinnedMesh);
    }

    static void AssertWrongThread(Action unload)
    {
        Exception? failure = null;
        var thread = new Thread(() => failure = Record.Exception(unload));
        thread.Start();
        thread.Join();
        Assert.Equal(NativeRendererRefusal.WrongThread, Assert.IsType<NativeRendererException>(failure).Reason);
    }
}
