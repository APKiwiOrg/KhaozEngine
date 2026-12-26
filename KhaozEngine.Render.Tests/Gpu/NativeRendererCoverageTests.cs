using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Attachments.Render3D;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererCoverageTests
{
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoverageRefusesBeforeTheUncoveredHostDraws(bool tileWorld)
    {
        using var data = new CoverageBindingFixture();
        using var gpu = OpenCandidate();
        using var device = new SceneGpuCreationRecorder(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 48, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, framebuffer.Outputs, renderer: RendererKind.Native);
        var hosts = data.Meshes.Select(scene.LoadSkinnedMesh).ToArray();
        device.TakeCreations();

        IAttachmentCoverageScene adapter = tileWorld ? new Scene3DTileWorldScene(scene) : new Scene3DAttachmentScene(scene);
        var admission = Assert.Throws<CoverageFrameStateException>(() =>
        {
            using var host = adapter.CreateHostCoverage(data.Skeleton, hosts, data.Table);
        });
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, admission.Reason);

        using var binding = new HostCoverageBinding(adapter, data.Skeleton, hosts, data.Actor, data.Table);
        Assert.False(binding.TrySetEquipment([data.Equipment()], out var equipment));
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, equipment.Code);
        Assert.True(binding.TrySetEquipment([], out var empty));
        Assert.Equal(default, empty);
        Assert.True(data.Prepare(binding, out var coverage, out var preparation));
        Assert.Equal(default, coverage);
        Assert.Equal(default, preparation);
        Assert.Empty(binding.PreparedEquipmentDraws.ToArray());
        Assert.False(adapter.TryStageCoverageEquipment(data.Actor, 17, [], [], [], out var staging));
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, staging.Code);
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, scene.CoverageFailureFor(data.Actor).Code);
        Assert.Empty(device.TakeCreations());

        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Camera.Frame(Vector3.Zero, new Vector3(3, 2, 2));
        scene.FrustumCulling = false;
        scene.Begin();
        foreach (var mesh in hosts)
            adapter.DrawSkinned(new SkinnedInstanceDraw(mesh, Matrix4x4.Identity) { Motion = data.Actor, Coverage = coverage }, data.Palette);
        scene.PrepareFrame(64, 48);
        var packet = scene.LastNativeFramePacket;
        var features = NativeFrameSettingsTests.Block(packet, khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES);
        var mask = MemoryMarshal.Read<khaoz_render_required_features>(packet.Slice((int)features.offset, (int)features.size)).bits;
        Assert.Equal(0UL, mask & (1UL << ((int)NativeRendererFeature.Coverage - 1)));
        using var commands = device.Factory.CreateCommandList();
        Assert.Equal(["Command list"], device.TakeCreations());
        using (GpuRecording.Open(device, commands, nameof(CoverageRefusesBeforeTheUncoveredHostDraws)))
            scene.RenderInternal(commands, 64, 48, framebuffer);
        device.Submit(commands);
        Assert.Equal(hosts.Length, scene.DrawnSkinnedInstances);
        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
        Assert.Empty(device.TakeCreations());
        CheckValidation(gpu.GpuDevice);
    }
}
