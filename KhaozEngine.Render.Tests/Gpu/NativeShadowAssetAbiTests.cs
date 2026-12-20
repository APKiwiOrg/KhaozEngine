using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.AlphaCutoutShadowGpuTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeShadowAssetAbiTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData(0.5f)]
    public void MaskedAssetLeavesItsHoleLitAndItsOpaqueBandsShadowed(float cutoff)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var renderer = NativeRendererHandle.Create(device, target.Outputs);
        PrepareMaskedBox(renderer, cutoff);

        byte[] image = Record(device, renderer, target, texture);
        var (left, hole, right) = BoxShadowRatios(image);
        output.WriteLine($"Masked asset ground luminance relative to lit ground was left {left:R}, hole {hole:R}, right {right:R}.");
        Assert.True(hole > 0.97f);
        Assert.True(left < 0.8f);
        Assert.True(right < 0.8f);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(0.5f)]
    public unsafe void RetryingADiscardedRecordWritesTheAtlasAndMatchesACleanRecording(float cutoff)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var renderer = NativeRendererHandle.Create(device, target.Outputs);
        using var clean = NativeRendererHandle.Create(device, target.Outputs);
        PrepareMaskedBox(renderer, cutoff);
        PrepareMaskedBox(clean, cutoff);

        using (var failed = device.Factory.CreateCommandList())
        {
            using (GpuRecording.Open(device, failed, nameof(RetryingADiscardedRecordWritesTheAtlasAndMatchesACleanRecording)))
            {
                khaoz_render_record_results result;
                khaoz_render_refusal refusal;
                int status = KhaozNative.khaoz_render_record(renderer.Token, ((INativeGpuToken)failed).NativeToken,
                    0, &result, &refusal);
                (failed as IGpuCommandListNativeRecording)?.AfterNativeRecording();
                Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_FAULTED, status);
                Assert.Equal((uint)khaoz_render_reason.KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE, refusal.reason);
            }
        }
        byte[] retried = Record(device, renderer, target, texture);
        Span<byte> bytes = stackalloc byte[sizeof(khaoz_render_shadow_diagnostics)];
        int length = renderer.CopyRecordedDiagnostics((uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW,
            bytes);
        Assert.Equal(bytes.Length, length);
        var diagnostics = MemoryMarshal.Read<khaoz_render_shadow_diagnostics>(bytes);
        Assert.True((diagnostics.flags & (uint)khaoz_render_shadow_pass_flags.KHAOZ_RENDER_SHADOW_RENDERED) != 0);

        byte[] expected = Record(device, clean, target, texture);
        Assert.Equal(expected, retried);
        CheckValidation(device);
    }

    internal static GpuTextureDescription TargetDescription =>
        GpuTextureDescription.Texture2D(W, H, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);

    private static byte[] Record(IGpuDevice device, NativeRendererHandle renderer, IGpuFramebuffer target, IGpuTexture texture)
    {
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(NativeShadowAssetAbiTests)))
            renderer.Record(commands, target).ThrowIfFailed();
        device.Submit(commands);
        return GpuReadback.ToRgba(device, texture, W, H);
    }

    internal static void CheckValidation(IGpuDevice device)
    {
        if (device is CppGpuDevice vulkan)
        {
            Assert.True(vulkan.ValidationState.Armed);
            Assert.Equal(0u, vulkan.ValidationState.Errors);
        }
    }

    private static void PrepareMaskedBox(NativeRendererHandle renderer, float cutoff)
    {
        renderer.RegisterPrograms();
        ulong albedo = renderer.CreateTexture(CenterBandAlbedo(), TexN, TexN, TextureMipPolicy.None);
        ulong masked = renderer.CreateMaterial(albedo, cutoff);
        ulong opaque = renderer.CreateMaterial(0, 0f);
        const ulong boxKey = 1, floorKey = 2;
        CreateMesh(boxKey, masked, MeshPrimitives.Box(1f));
        CreateMesh(floorKey, opaque, MeshPrimitives.Tile(60f, 0.1f));

        var camera = new IsoCamera3D { AspectRatio = (float)W / H };
        FrameProbeCamera(camera);
        var view = new FrameView(camera.View, camera.Projection, camera.ViewProjection, camera.ViewProjection,
            Vector3.Zero, 1600, 900, 1, Vector2.Zero);
        var viewport = new NativeFrameViewInputs(0, 0, W, H, W, H, camera.Eye, false, 0);
        var post = new PixelPostProcessSettings
        {
            Background = BackgroundMode.Solid, Outline = false, LightDirection = Light,
            BackgroundColor = new Color(0.02f, 0.03f, 0.05f, 1f),
        };
        var settings = post.Quality.Shadows;
        var shadow = new khaoz_render_shadow_settings
        {
            requested_mode = (uint)ShadowMode.ShadowMap, effective_mode = (uint)ShadowMode.ShadowMap,
            resolution = (uint)settings.ShadowMapResolution, cascade_count = (uint)settings.ShadowCascadeCount,
            near_distance = settings.ShadowNearDistance, max_distance = settings.ShadowMaxDistance,
            strength = settings.ShadowStrength, constant_bias = settings.ShadowConstantBias,
            slope_bias = settings.ShadowSlopeBias, blend = settings.ShadowCascadeBlend, normal_offset = settings.ShadowNormalOffset,
        };
        shadow.camera_forward[0] = camera.Forward.X;
        shadow.camera_forward[1] = camera.Forward.Y;
        shadow.camera_forward[2] = camera.Forward.Z;
        NativeShadowMath.Write(ref shadow, camera.ViewProjection, Vector3.Normalize(post.LightDirection));
        var packetSettings = new NativeFrameSettings(post, shadow: in shadow);
        NativeRigidDraw[] draws =
        [
            new(boxKey, new RigidInstanceDraw(default, BoxXform)),
            new(floorKey, new RigidInstanceDraw(default, Matrix4x4.Identity)
            {
                Tint = new Color(0.60f, 0.61f, 0.63f, 1f),
            }),
        ];
        var writer = new NativeFramePacketWriter();
        renderer.Prepare(writer.Write(in view, in viewport, draws, out _, in packetSettings));

        void CreateMesh(ulong key, ulong material, GltfMesh mesh)
        {
            var normals = new Vector3[mesh.Vertices.Length];
            renderer.CreateMesh(key, material, mesh.Vertices, normals, GpuIndexFormat.UInt32,
                MemoryMarshal.AsBytes(mesh.Indices32.AsSpan()));
        }
    }
}
