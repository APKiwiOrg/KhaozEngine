using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed partial class NativeSceneRendererTests
{
    const int Width = 64;
    const int Height = 48;

    [NativeFact]
    public void VulkanFramePreparesAndRecordsAnAnchoredPacket()
    {
        using var device = Assert.IsType<CppGpuDevice>(new CppVulkanProvider().CreateHeadless().Device);
        AssertFrame(device);
    }

    [MetalCandidateFact]
    public void MetalFramePreparesAndRecordsAnAnchoredPacket()
    {
        using var device = Assert.IsType<CppMetalDevice>(new CppMetalProvider().CreateHeadless().Device);
        AssertFrame(device);
    }

    [MetalCandidateFact]
    public void MetalSceneResolvesItsRegisteredProgram()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        AssertSceneProgram(device);
    }

    [NativeFact]
    public void VulkanSceneResolvesItsRegisteredProgram()
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        AssertSceneProgram(device);
    }

    [MetalCandidateFact]
    public void MetalPacketDigestIsAvailableOnlyAfterTheCurrentPacketPrepares()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var renderer = new NativeSceneRenderer(device, target.Outputs, keepUploads: false);
        renderer.RegisterPrograms();

        var identity = Matrix4x4.Identity;
        var view = new FrameView(identity, identity, identity, identity, Vector3.Zero, Width, Height, 0, Vector2.Zero);
        var inputs = new NativeFrameViewInputs(0, 0, Width, Height, Width, Height, Vector3.Zero, false, 0);
        var environment = new khaoz_render_environment_settings
        {
            flags = (uint)khaoz_render_environment_flags.KHAOZ_RENDER_ENVIRONMENT_SKY,
        };
        var post = new PixelPostProcessSettings();

        Assert.Null(renderer.LastPacketDigest);
        Write(new NativeFrameSettings(post, environment: environment));
        Assert.Null(renderer.LastPacketDigest);
        renderer.Prepare(in inputs, default, 0);
        ulong before = Assert.IsType<ulong>(renderer.LastPacketDigest);

        environment.disc_count = KhaozNative.KHAOZ_RENDER_MAX_SKY_DISCS + 1;
        Write(new NativeFrameSettings(post, environment: environment));
        Assert.Null(renderer.LastPacketDigest);
        var refusal = Assert.Throws<NativeRendererException>(() => renderer.Prepare(in inputs, default, 0));
        Assert.Equal(NativeRendererRefusal.PacketMalformed, refusal.Reason);
        Assert.Equal((uint)khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS, refusal.PacketBlockKind);
        Assert.Null(renderer.LastPacketDigest);

        environment.disc_count = 0;
        inputs = inputs with { EffectTimeSeconds = 1 };
        Write(new NativeFrameSettings(post, environment: environment));
        Assert.Null(renderer.LastPacketDigest);
        renderer.Prepare(in inputs, default, 0);
        Assert.NotEqual(before, Assert.IsType<ulong>(renderer.LastPacketDigest));

        void Write(NativeFrameSettings settings) => renderer.Write(in view, in inputs, [], default, in settings,
            default, default, default, default, default, default, default, default);
    }

    static unsafe void AssertSceneProgram(IGpuDevice device)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        scene.Begin();
        scene.PrepareFrame(Width, Height);

        ulong renderer = scene.NativeRendererTokenForTests;

        ReadOnlySpan<byte> id = "model.rigid"u8;
        fixed (byte* name = id)
        {
            var key = new khaoz_render_program_key { id = (sbyte*)name, id_bytes = (uint)id.Length };
            ulong program;
            khaoz_render_program_refusal refusal;
            int status = KhaozNative.khaoz_render_program_resolve(renderer, &key, &program, &refusal);
            Assert.Equal(0, status);
            Assert.NotEqual(0ul, program);
        }

        var duplicate = Assert.Throws<NativeRendererException>(() => NativeBundlePrograms.Register(renderer, device.Backend));
        Assert.Equal(NativeRendererRefusal.ProgramDuplicate, duplicate.Reason);
        Assert.Equal(renderer, duplicate.RendererToken);
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        uint row = Assert.IsType<uint>(duplicate.ProgramIndex);
        Assert.InRange(row, 0u, (uint)bundle.Programs.Count - 1);
        Assert.Equal(bundle.Programs[(int)row].Id, duplicate.ProgramId);
        Assert.Equal(bundle.Programs[(int)row].Variant, duplicate.ProgramVariant);
    }

    static readonly (bool GpuSkinning, WaterGridMode Grid)[] WarmFrames = [(true, WaterGridMode.CameraFocused), (false, WaterGridMode.Clipmap)];

    [NativeFact]
    public void WarmVulkanBackHalfAllocatesNoManagedBytes()
    {
        foreach (var (gpuSkinning, grid) in WarmFrames)
        {
            using var device = new CppVulkanProvider().CreateHeadless().Device;
            AssertWarmAllocations(device, gpuSkinning, grid);
        }
    }

    [MetalCandidateFact]
    public void WarmMetalBackHalfAllocatesNoManagedBytes()
    {
        foreach (var (gpuSkinning, grid) in WarmFrames)
        {
            using var device = new CppMetalProvider().CreateHeadless().Device;
            AssertWarmAllocations(device, gpuSkinning, grid);
        }
    }

    static void AssertWarmAllocations(IGpuDevice device, bool gpuSkinning, WaterGridMode grid)
    {
        foreach (bool timing in new[] { false, true })
        {
            AssertWarmFrameAllocation(device, gpuSkinning, grid, timing);
            AssertWarmMotionAllocation(device, gpuSkinning, timing);
        }
    }

    static void AssertFrame(IGpuDevice device)
    {
        AssertAnchoredFrame(device, MotionKey.None);
        AssertAnchoredFrame(device, MotionKey.From(5));
    }

    static void AssertAnchoredFrame(IGpuDevice device, MotionKey motion)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var mesh = scene.LoadMesh(MeshPrimitives.Box());
        var draw = new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(.25f, 0, 2)) { Motion = motion };
        var anchor = new RenderAnchor(16_777_217, 0, 0);
        scene.Begin();
        scene.DrawAnchored(in draw, anchor);
        scene.EffectTimeSeconds = 2.5f;
        scene.CameraCut();
        scene.PrepareFrame(Width, Height);

        FrameView view = scene.CurrentFrameView;
        var inputs = new NativeFrameViewInputs(0, 0, Width, Height, Width, Height, scene.Camera.Eye, true, 2.5f);
        var writer = new NativeFramePacketWriter();
        ulong meshKey = ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;
        var settings = new NativeFrameSettings(scene.Post);
        writer.Write(in view, in inputs, [new(meshKey, draw, anchor, MainPassCulled: true)], in settings);
        Assert.Equal(writer.ComputeDigest(), scene.LastNativePacketDigest);
        Assert.Null(scene.LastFrameRenderer);

        using (GpuRecording.Open(device, commands, nameof(AssertFrame)))
        {
            Assert.True(scene.TryRecordNativeFrame(commands, Width, Height, target, out var frame));
            Assert.Equal(3u, frame.RecordResults.recorded_draw_count);
        }

        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
    }

    static void AssertWarmFrameAllocation(IGpuDevice device, bool gpuSkinning, WaterGridMode grid, bool timing)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        var shadows = new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, PointShadows = new PointShadowSettings { FaceResolution = 64 },
        };
        using var scene = new Scene3D(device, target.Outputs, shadows, renderer: RendererKind.Native) { UseGpuSkinning = gpuSkinning, EnableTiming = timing };
        var mesh = scene.LoadMesh(MeshPrimitives.Box());
        var draw = new RigidInstanceDraw(mesh, Matrix4x4.Identity) { CutInsideInteriors = true };
        scene.InteriorCut = InteriorCutStage.Field(Vector3.Zero);
        var prop = scene.LoadProp(PropStage.Parts());
        var ground = scene.LoadMesh(TileGroundSamples.HexPatch(), TileGroundSamples.LoadReliefSet(scene));
        var terrain = scene.LoadMesh(SplatSamples.Chunk(.5f), SplatSamples.LoadSet(scene));
        scene.TerrainCastsShadows = true;
        var tube = SkinnedMeshBuilder.BuildTube(.22f, 1.5f, 6, 4, 3, Axis.Y);
        var skin = new SkinnedInstanceDraw(scene.LoadSkinnedMesh(tube), Matrix4x4.Identity);
        var pose = tube.RestPose;
        var bed = scene.LoadWaterOpticsField(new WaterOpticsField(2, 2, [2f, 1f, 2f, 1f]));
        var water = new WaterPlane(0, 0, 0, 2, look: new WaterLook { WaterColumnLight = true, UnderwaterCaustics = true }, floorY: -1,
            optics: new WaterOpticsBinding(bed, new Vector3(-8f, 0f, -8f), new Vector2(16f)));
        var sea = new WaterPlane(0, -.2f, 0, 3, look: new WaterLook { WaveSource = WaterWaveSource.FftOcean, UnderwaterCaustics = true });
        var pool = new WaterSurfaceMesh(scene.LoadWaterMesh(MeshPrimitives.Plane(2, 2), WaterSurfaceDomain.Encode([new(-1, -1), new(1, -1), new(0, 1)])),
            default, Matrix4x4.CreateTranslation(0, .1f, 0), new WaterLook { WaveSource = WaterWaveSource.FftOcean, WaterColumnLight = true });
        scene.Post.Water.SeaState.CascadeResolution = 32;
        scene.Post.Water.GridMode = grid;
        scene.Post.Water.Bathymetry = new WaterBathymetry(8, 0f, 0f, 4f);
        var billboardTexture = scene.LoadTexture([100, 230, 210, 255], 1, 1, TextureMipPolicy.None);
        var meadow = scene.CreateFoliageBatch([new FoliageInstance(mesh, Matrix4x4.Identity, .2f, CastsShadows: true), new FoliageInstance(prop.Parts[3], Matrix4x4.Identity, .4f)]);
        var breeze = new FoliageRenderSettings { WindStrength = .5f };
        FoliageInteractor[] walkers = [new FoliageInteractor(Vector3.UnitX, 2f)];
        Vector3 lamp = new(.5f, 3f, .5f), torch = new(-1f, 2f, .5f);
        // The lamps have their atlas in the second frame and a row for the skin in the third.
        for (int frame = 0; frame < 3; frame++)
        {
            scene.Begin();
            scene.Draw(in draw);
            scene.Draw(prop, Matrix4x4.Identity);
            scene.Draw(ground, Matrix4x4.Identity);
            scene.Draw(terrain, Matrix4x4.Identity);
            scene.DrawFoliage(meadow, Vector3.Zero, in breeze, walkers);
            scene.DrawSkinned(skin, pose);
            scene.AddLight(lamp, Color.White, 8f, 1f, LightShadow.Static(1));
            scene.AddLight(torch, Color.White, 8f, 1f, LightShadow.Dynamic);
            scene.DrawWater(in water);
            scene.DrawMeshSilhouette(mesh, Matrix4x4.Identity, Color.White, .05f, cutInsideInteriors: true);
            scene.DrawMeshOutline(mesh, Matrix4x4.Identity, Color.White, 2f);
            scene.DrawSkinnedOutline(skin.Mesh, pose, Matrix4x4.Identity, Color.White, 2f);
            scene.DrawWater(in sea);
            scene.DrawWater(in pool);
            scene.DebugFilledQuad(Vector3.Zero, .25f, Color.White);
            scene.DebugWireCircle(Vector3.Zero, Vector3.UnitY, .45f, Color.White);
            NativeRendererVertexEffectsTests.DrawVertexEffects(scene, Vector3.Zero);
            scene.DrawOverlayMesh(mesh, Matrix4x4.Identity);
            scene.DrawBillboard(billboardTexture, Vector3.Zero, .35f, Color.White);
            NativeRendererParticleTests.DrawShapes(scene, Vector3.Zero, 68);
            scene.DrawParticle(new ParticleSprite
            {
                Position = Vector3.UnitY,
                Size = .35f,
                Color = Color.White,
                Flipbook = new ParticleFlipbook(billboardTexture, 1, 1),
            });
            scene.EffectTimeSeconds = frame / 64f;
            scene.PrepareFrame(Width, Height);
            using (GpuRecording.Open(device, commands, nameof(AssertWarmFrameAllocation)))
                Assert.True(scene.TryRecordNativeFrame(commands, Width, Height, target, out _));
            // Only the first frame builds a clipmap grid.
            AssertNoKeptUploads(scene);
        }

        scene.Begin();
        var keyed = draw with { Motion = MotionKey.From(5) };
        var keyedSkin = skin with { Motion = MotionKey.From(6) };
        long drawBytes, prepareBytes, recordBytes;
        bool recorded;
        using (AllocationRegion.Start("a warm native frame whose first keyed draws are inactive"))
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            scene.Draw(in keyed);
            scene.Draw(prop, Matrix4x4.Identity);
            scene.Draw(ground, Matrix4x4.Identity);
            scene.Draw(terrain, Matrix4x4.Identity);
            scene.DrawFoliage(meadow, Vector3.Zero, in breeze, walkers);
            scene.DrawSkinned(keyedSkin, pose);
            scene.AddLight(lamp, Color.White, 8f, 1f, LightShadow.Static(1));
            scene.AddLight(torch, Color.White, 8f, 1f, LightShadow.Dynamic);
            scene.DrawWater(in water);
            scene.DrawMeshSilhouette(mesh, Matrix4x4.Identity, Color.White, .05f, cutInsideInteriors: true);
            scene.DrawMeshOutline(mesh, Matrix4x4.Identity, Color.White, 2f);
            scene.DrawSkinnedOutline(skin.Mesh, pose, Matrix4x4.Identity, Color.White, 2f);
            scene.DrawWater(in sea);
            scene.DrawWater(in pool);
            scene.DebugFilledQuad(Vector3.Zero, .25f, Color.White);
            scene.DebugWireCircle(Vector3.Zero, Vector3.UnitY, .45f, Color.White);
            NativeRendererVertexEffectsTests.DrawVertexEffects(scene, Vector3.Zero);
            scene.DrawOverlayMesh(mesh, Matrix4x4.Identity);
            scene.DrawBillboard(billboardTexture, Vector3.Zero, .35f, Color.White);
            NativeRendererParticleTests.DrawShapes(scene, Vector3.Zero, 68);
            scene.DrawParticle(new ParticleSprite
            {
                Position = Vector3.UnitY,
                Size = .35f,
                Color = Color.White,
                Flipbook = new ParticleFlipbook(billboardTexture, 1, 1),
            });
            scene.EffectTimeSeconds = 3 / 64f;
            drawBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            before = GC.GetAllocatedBytesForCurrentThread();
            scene.PrepareFrame(Width, Height);
            prepareBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            using (GpuRecording.Open(device, commands, nameof(AssertWarmFrameAllocation)))
            {
                before = GC.GetAllocatedBytesForCurrentThread();
                recorded = scene.TryRecordNativeFrame(commands, Width, Height, target, out _);
                recordBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        Assert.True(recorded);
        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
        Assert.True(scene.QueuedInstancesForTests[0].CutInsideInteriors);
        Assert.Equal(1, scene.DrawnSkinnedInstances);
        Assert.Equal(3 + PropStage.PartCount, scene.DrawnInstances);
        Assert.Equal((2, 0L), (scene.LastFoliageStats.SubmittedPatches, scene.LastFoliageStats.InstanceUploadBytes));
        Assert.NotEqual(0, scene.FoliageShadowDrawCalls);
        Assert.Equal(6, scene.FoliagePointShadowDrawCalls);
        Assert.Equal((2, true), (scene.WaterColumnLightDiagnostics.OptedInPlanes, scene.WaterColumnLightDiagnostics.CopyRan));
        Assert.NotEqual(0, scene.WaterVolumeClusters.ReferenceCount);
        Assert.Equal((1, 1), (scene.WaterCausticDiagnostics.DrawnPlanes, scene.WaterCausticDiagnostics.FftPlanes));
        Assert.NotEqual(0, scene.LastShadowPassDiagnostics.SkinnedDrawCalls);
        Assert.NotEqual(0, scene.LastShadowPassDiagnostics.PointStaticTransientSkinnedDrawCalls);
        Assert.Equal(0L, drawBytes);
        Assert.Equal(0L, prepareBytes);
        Assert.Equal(0L, recordBytes);
        AssertNoKeptUploads(scene);
    }

    // Every other view is dropped after its preparation, so the measured frame also hands over the skins of one.
    static void AssertWarmMotionAllocation(IGpuDevice device, bool gpuSkinning, bool timing)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, new ShadowSettings { Mode = ShadowMode.Off }, renderer: RendererKind.Native)
        {
            UseGpuSkinning = gpuSkinning, ForceTemporalForTests = true, EnableTiming = timing,
        };
        var tube = SkinnedMeshBuilder.BuildTube(.22f, 1.5f, 6, 4, 3, Axis.Y);
        var skin = new SkinnedInstanceDraw(scene.LoadSkinnedMesh(tube), Matrix4x4.Identity) { Motion = MotionKey.From(6) };
        Matrix4x4[][] poses = [MotionTestScene.Bent(tube, .1f), MotionTestScene.Bent(tube, .2f)];
        var plant = scene.CreateFoliageBatch([new FoliageInstance(scene.LoadMesh(MeshPrimitives.Box()), Matrix4x4.Identity, .2f)]);
        var breeze = new FoliageRenderSettings { WindStrength = .5f };
        for (int frame = 0; frame < 6; frame++) Frame(frame);

        long allocated;
        using (AllocationRegion.Start("a warm native frame that writes skin and foliage motion after a dropped view"))
            allocated = Frame(6);
        Assert.Equal((1, 1), (scene.LastTemporalDiagnostics.KeyedSkinned, scene.LastFoliageStats.SubmittedPatches));
        Assert.True(scene.LastTemporalDiagnostics.HistoryValid);
        Assert.Equal(0L, allocated);
        AssertNoKeptUploads(scene);

        long Frame(int frame)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            scene.Begin();
            scene.DrawSkinned(skin, poses[frame % 2]);
            scene.DrawFoliage(plant, Vector3.Zero, in breeze);
            scene.PrepareFrame(Width, Height);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (frame % 2 != 0) return bytes;
            bool recorded;
            using (GpuRecording.Open(device, commands, nameof(AssertWarmMotionAllocation)))
            {
                before = GC.GetAllocatedBytesForCurrentThread();
                recorded = scene.TryRecordNativeFrame(commands, Width, Height, target, out _);
                bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Assert.True(recorded);
            return bytes;
        }
    }

    // A scene of a game asks for no copies, and a test that needs them asks when it creates its scene.
    static void AssertNoKeptUploads(Scene3D scene) => Assert.All(
        [KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE, KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL,
         KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS, KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES,
         KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS, KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS,
         KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS, KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES,
         KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS, KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES,
         KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES, KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS,
         KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS],
        (khaoz_render_diagnostic_kind kind) => Assert.Equal(0, scene.CopyNativeRecordedDiagnostics((uint)kind, [])));

    static IGpuTexture MakeTarget(IGpuDevice device) =>
        device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Width, Height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
}
