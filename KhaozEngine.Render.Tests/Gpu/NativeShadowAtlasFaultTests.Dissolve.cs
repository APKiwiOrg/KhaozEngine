using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.AlphaCutoutShadowGpuTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeShadowAtlasFaultTests
{
    const byte DelayDescriptorFailure = 111;
    const byte DelayPipelineFailure = 112;

    // The first frame that dissolves creates a pipeline and a cascade window for each of its three routes, the set
    // that stands in for an interior cut and the masked mesh's albedo set.
    [NativeRendererFaultTheory]
    [InlineData(DelayPipelineFailure, 1)]
    [InlineData(DelayPipelineFailure, 2)]
    [InlineData(DelayPipelineFailure, 3)]
    [InlineData(DelayDescriptorFailure, 1)]
    [InlineData(DelayDescriptorFailure, 2)]
    [InlineData(DelayDescriptorFailure, 3)]
    [InlineData(DelayDescriptorFailure, 4)]
    [InlineData(DelayDescriptorFailure, 5)]
    public void ARefusedDissolvingRouteLeavesTheCascadesForTheRetry(byte fault, int creation)
    {
        var native = Frames(RendererKind.Native);
        var managed = Frames(RendererKind.Managed);
        Assert.Equal(managed.Select(frame => frame.State), native.Select(frame => frame.State));
        Assert.Equal(managed.Select(frame => frame.Pixels), native.Select(frame => frame.Pixels));
        Assert.Equal([true, true, false, true], native.Select(frame => frame.State.Rendered));

        List<(CascadeFrame State, byte[] Pixels)> Frames(RendererKind renderer)
        {
            var settings = new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2,
            };
            using var stage = new DissolveStage(renderer, settings);
            var scene = stage.Scene;
            scene.Post.LightDirection = Light;
            FrameProbeCamera(scene.Camera);
            var floor = scene.LoadMesh(MeshPrimitives.Tile(60f, .1f));
            var box = scene.LoadMesh(MeshPrimitives.Box(1f));
            var masked = scene.LoadMesh(MeshPrimitives.Box(1f),
                new Scene3D.SurfaceMaps(scene.LoadTexture(CenterBandAlbedo(), TexN, TexN), alphaCutoff: .5f));
            var frames = new List<(CascadeFrame, byte[])>();
            Record(dissolving: false);
            Draw(dissolving: true);
            if (renderer == RendererKind.Native) stage.RefuseRecord(fault, creation);
            Record(dissolving: true);
            Record(dissolving: true);
            Record(dissolving: false);
            return frames;

            void Draw(bool dissolving)
            {
                scene.Begin();
                scene.Draw(floor, Matrix4x4.Identity);
                var left = new RigidInstanceDraw(box, BoxXform * Matrix4x4.CreateTranslation(-3f, 0f, 0f));
                var right = left with { World = BoxXform * Matrix4x4.CreateTranslation(3f, 0f, 0f) };
                var middle = new RigidInstanceDraw(masked, BoxXform) { CastsShadows = false };
                if (dissolving)
                {
                    left = left with { Dissolve = .5f };
                    right = right with { Dissolve = .35f, InvertShadowDissolve = true };
                    middle = middle with { CastsShadows = true, Dissolve = .3f, InvertShadowDissolve = true };
                }
                scene.Draw(left);
                scene.Draw(right);
                scene.Draw(middle);
            }

            void Record(bool dissolving)
            {
                Draw(dissolving);
                byte[] pixels = stage.Record();
                var shadow = scene.LastShadowPassDiagnostics;
                frames.Add((new(shadow.Rendered, shadow.Skipped, shadow.HadPrevious, shadow.CasterDataChanged,
                    shadow.TotalRigidSpanCount, shadow.RigidDrawCalls), pixels));
            }
        }
    }

    // Native creates the clear pipeline first. The stand-in for an interior cut and the slot of the skins come before any
    // face buffer or set, and the skinned pipelines after the rigid ones.
    [NativeRendererFaultTheory]
    [InlineData(DelayPipelineFailure, 3, 2)]
    [InlineData(DelayPipelineFailure, 4, 3)]
    [InlineData(DelayPipelineFailure, 5, 5)]
    [InlineData(DelayPipelineFailure, 6, 6)]
    [InlineData(DelayPipelineFailure, 7, 7)]
    [InlineData(DelayDescriptorFailure, 1, 1)]
    [InlineData(DelayDescriptorFailure, 2, 2)]
    [InlineData(DelayDescriptorFailure, 3, 3)]
    [InlineData(DelayBufferFailure, 1, 1)]
    [InlineData(DelayBufferFailure, 2, 2)]
    public void ARefusedDissolvingPointCasterLeavesNoAtlasUntilTheRequestChanges(byte fault, int creation, int managedCreation)
    {
        var native = Frames(RendererKind.Native);
        var managed = Frames(RendererKind.Managed);
        Assert.Equal(managed.Select(frame => frame.State), native.Select(frame => frame.State));
        Assert.Equal(managed.Select(frame => frame.Pixels), native.Select(frame => frame.Pixels));
        Assert.Equal([(false, 0), (false, 0), (false, 0), (true, 1), (true, 1), (true, 1)],
            native.Select(frame => (frame.State.Layout.Enabled, frame.State.ShadowedLights)));
        Assert.Equal([false, true, true, false, false, false], native.Select(frame => frame.State.Layout.Degraded));
        Assert.Equal(1, native[^1].State.Layout.TransientAtlasRows);

        List<(PointFrame State, byte[] Pixels)> Frames(RendererKind renderer)
        {
            var budget = new PointShadowSettings { FaceResolution = 64, MaxShadowedLights = 2 };
            var logger = new RecordingLogger();
            using var stage = new DissolveStage(renderer, new ShadowSettings { Mode = ShadowMode.Off, PointShadows = budget }, logger);
            var scene = stage.Scene;
            PointShadowScene.Setup(scene);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            var floor = scene.LoadMesh(MeshPrimitives.Plane(40f, 40f));
            var box = scene.LoadMesh(MeshPrimitives.Box());
            var tube = SkinnedMeshBuilder.BuildTube(.4f, 2f, 6, 4, 3, Axis.Y);
            var skin = scene.LoadSkinnedMesh(tube);
            var frames = new List<(PointFrame, byte[])>();
            Record();
            stage.Arm(fault, renderer == RendererKind.Native ? creation : managedCreation);
            Record();
            Record();
            Assert.Single(logger.Errors);
            var changed = budget.Clone();
            changed.FaceResolution = 96;
            scene.RequestPointShadowSettings(changed);
            for (int i = 0; i < 3; i++) Record();
            Assert.Single(logger.Errors);
            return frames;

            void Record()
            {
                scene.Begin();
                scene.Draw(floor, Matrix4x4.Identity);
                var wall = new RigidInstanceDraw(box, Matrix4x4.CreateScale(.4f, 3f, 6f) * Matrix4x4.CreateTranslation(2.2f, 1.5f, 0f));
                scene.Draw(wall with { Dissolve = .5f });
                scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(-1f, .5f, frames.Count * .3f))
                    { Dissolve = .4f, InvertShadowDissolve = true, ShadowMobility = ShadowCasterMobility.Dynamic });
                scene.DrawSkinned(new SkinnedInstanceDraw(skin, Matrix4x4.CreateTranslation(.6f, 0f, -1.6f)) { Dissolve = .3f }, tube.RestPose);
                scene.AddLight(new Vector3(0, 2, 0), Color.White, 12f, PointShadowScene.Intensity, LightShadow.Static(101));
                byte[] pixels = stage.Record();
                var work = scene.LastShadowPassDiagnostics;
                frames.Add((new(scene.ResolvedPointShadows, scene.PointShadowedLights, work.PointDynamicRenders,
                    work.PointStaticRebuilds, work.PointFaceDrawCalls), pixels));
            }
        }
    }

    readonly record struct CascadeFrame(bool Rendered, bool Skipped, bool HadPrevious, bool CasterDataChanged, int Spans, int Draws);

    // One device for each renderer, because a second renderer on one device reuses memory the first one freed.
    sealed class DissolveStage : IDisposable
    {
        readonly GpuDeviceContext _gpu = NativeRendererParityTests.OpenCandidate();
        readonly CppGpuDevice _device;
        readonly IGpuTexture _texture;
        readonly IGpuFramebuffer _target;
        readonly nint _fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);

        internal DissolveStage(RendererKind renderer, ShadowSettings settings, RecordingLogger? logger = null)
        {
            _device = Assert.IsType<CppGpuDevice>(_gpu.GpuDevice);
            _texture = _device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
            _target = _device.Factory.CreateFramebuffer(null, _texture);
            Scene = new Scene3D(_device, _target.Outputs, settings, logger, renderer: renderer);
            Scene.Post.Background = BackgroundMode.Solid;
        }

        internal Scene3D Scene { get; }

        internal void Arm(byte fault, int creation)
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(NativeLibrary.GetExport(_fixture, "gpu_fixture_control"));
            for (int i = 0; i < creation; i++) control(fault);
        }

        internal byte[] Record()
        {
            Scene.PrepareFrame(W, H);
            using var commands = _device.Factory.CreateCommandList();
            using (GpuRecording.Open(_device, commands, nameof(DissolveStage)))
                Scene.RenderInternal(commands, W, H, _target);
            _device.Submit(commands);
            return GpuReadback.ToRgba(_device, _texture, W, H);
        }

        internal void RefuseRecord(byte fault, int creation)
        {
            Scene.PrepareFrame(W, H);
            using var commands = _device.Factory.CreateCommandList();
            using (GpuRecording.Open(_device, commands, nameof(DissolveStage)))
            {
                Arm(fault, creation);
                Assert.False(Scene.TryRecordNativeFrame(commands, W, H, _target, out var failure));
                Assert.Equal(NativeRendererRefusal.RecordGpuFailure, failure.ToException().Reason);
            }
        }

        public void Dispose()
        {
            _device.WaitForIdle();
            NativeShadowAssetAbiTests.CheckValidation(_device);
            Scene.Dispose();
            _target.Dispose();
            _texture.Dispose();
            _gpu.Dispose();
            NativeLibrary.Free(_fixture);
        }
    }
}
