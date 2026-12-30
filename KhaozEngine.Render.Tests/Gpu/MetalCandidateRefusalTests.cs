using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed partial class MetalCandidateRefusalTests
{
    [MetalCandidateFact]
    [SupportedOSPlatform("macos")]
    public void TimestampCapabilityAgreesWithPoolAdmission()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        Assert.Equal(PinnedMetalAdapter.Read().TakesTimestamps, device.Capabilities.SupportsTimestamps);
        if (device.Capabilities.SupportsTimestamps)
        {
            using var pool = device.Factory.CreateTimestampPool(2);
            Assert.Equal(2u, pool.Capacity);
            return;
        }

        var failure = Assert.Throws<GpuTimestampUnsupportedException>(() => device.Factory.CreateTimestampPool(2));
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, failure.Reason);
        Assert.Equal(GpuBackendKind.MetalNative, failure.Backend);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTimestampPool), failure.Command);
    }

    [Theory]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY, null, 0, GpuCloseRefusal.DeviceBusy, false)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD, null, 0, GpuCloseRefusal.OwnerThreadRequired, false)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "submission_admission", 0, GpuCloseRefusal.DeviceBusy, false)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "device_activity", 0, GpuCloseRefusal.DeviceBusy, false)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "device_activity", 7, GpuCloseRefusal.DeviceBusy, true)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "MTLCommandBuffer.renderCompletion", 0, GpuCloseRefusal.WorkPending, false)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "MTLCommandBuffer.presentCompletion", 0, GpuCloseRefusal.WorkPending, false)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "CAMetalDrawable.retirement", 0, GpuCloseRefusal.WorkPending, true)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "setLayer:", 0, GpuCloseRefusal.WorkPending, true)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "setLayerContentsRedrawPolicy:", 0, GpuCloseRefusal.WorkPending, true)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "setWantsLayer:", 0, GpuCloseRefusal.WorkPending, true)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "detach_device", 0, GpuCloseRefusal.WorkPending, true)]
    [InlineData((int)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE, "detach_device", 7, GpuCloseRefusal.WorkPending, true)]
    [Trait("Issue", "2402")]
    public unsafe void AClosingWindowMayHideOnceNoFrameIsAwaited(int nativeReason, string? operation,
        int deviceLoss, GpuCloseRefusal reason, bool hides)
    {
        nint call = Marshal.StringToCoTaskMemUTF8(operation);
        try
        {
            var native = new khaoz_gpu_refusal
            {
                reason = (uint)nativeReason,
                actual_kind = (uint)khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_COCOA,
                driver_call = (sbyte*)call,
                driver_result = deviceLoss,
            };
            var refusal = Assert.IsAssignableFrom<IGpuCloseOutcome>(CppMetalCall.Refusal(
                (int)khaoz_status_code.KHAOZ_ERROR_FAULTED, in native, nameof(IDisposable.Dispose), ""));
            Assert.Equal(reason, refusal.CloseRefusal);
            Assert.Equal(hides, refusal.MayHideWindow);
            Assert.Equal(GpuWindowKind.Cocoa, refusal.WindowKind);
        }
        finally { Marshal.FreeCoTaskMem(call); }
    }

    [MetalCandidateFact]
    public void ScissorIndexRefusalCarriesTheIndex()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => commands.SetScissorRect(1, 0, 0, 1, 1));
        Assert.Equal("index", refusal.ParamName);
        Assert.Equal(1u, refusal.ActualValue);
        commands.SetScissorRect(0, 0, 0, 1, 1);
        commands.End();
    }

    [MetalCandidateTheory]
    [InlineData("live")]
    [InlineData("released")]
    [InlineData("missing")]
    public void ABindOutsideARecordingIsRefusedAheadOfItsResource(string state)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var factory = device.Factory;
        using var texture = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, texture);
        using var shaders = factory.CreateShaders(LoadWitnessProgram(("bind-order", "")));
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, false),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = new(null, GpuPixelFormat.R8G8B8A8UNorm),
        });
        using var uniform = factory.CreateBuffer(new(16, GpuBufferUsage.UniformBuffer));
        using var geometry = factory.CreateBuffer(new(16, GpuBufferUsage.VertexBuffer | GpuBufferUsage.IndexBuffer));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("tint", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
        using var set = factory.CreateResourceSet(new(layout, uniform));
        using var commands = factory.CreateCommandList();
        (string Command, IDisposable Resource, Action<bool> Bind)[] binds =
        [
            (nameof(IGpuCommandList.SetFramebuffer), framebuffer, missing => commands.SetFramebuffer(missing ? null! : framebuffer)),
            (nameof(IGpuCommandList.SetPipeline), pipeline, missing => commands.SetPipeline(missing ? null! : pipeline)),
            (nameof(IGpuCommandList.SetGraphicsResourceSet), set, missing => commands.SetGraphicsResourceSet(0, missing ? null! : set)),
            (nameof(IGpuCommandList.SetVertexBuffer), geometry, missing => commands.SetVertexBuffer(0, missing ? null! : geometry)),
            (nameof(IGpuCommandList.SetIndexBuffer), geometry,
                missing => commands.SetIndexBuffer(missing ? null! : geometry, GpuIndexFormat.UInt16)),
            (CppMetalCommands.ComputeSetRecordingOperation, set, missing => commands.SetComputeResourceSet(0, missing ? null! : set)),
        ];
        // A bind the last recording accepted is refused again once it ended.
        commands.Begin();
        foreach (var (_, _, bind) in binds) bind(false);
        commands.End();
        if (state == "released")
            foreach (var (_, resource, _) in binds) resource.Dispose();

        foreach (var (command, _, bind) in binds)
        {
            var outside = Assert.Throws<GpuRecordingStateException>(() => bind(state == "missing"));
            Assert.Equal((GpuRecordingStateRefusal.CommandOutsideRecording, command, GpuBackendKind.MetalNative),
                (outside.Reason, outside.Command, outside.Backend));
        }

        device.Submit(commands);
        commands.Begin();
        if (state == "released")
            foreach (var (_, _, bind) in binds)
                Assert.Equal(GpuResourceOwnershipRefusal.NativeHandleReleased,
                    Assert.Throws<GpuResourceOwnershipDisposedException>(() => bind(false)).Reason);
        commands.End();
    }

    [MetalTimestampFact]
    public void TimestampTailRefusalsLeaveTheRecordingAdmitted()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        using var pool = device.Factory.CreateTimestampPool(2);
        using var unused = device.Factory.CreateTimestampPool(2);
        using var commands = device.Factory.CreateCommandList();
        using var otherCommands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        var tail = Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands);
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording,
            Assert.Throws<GpuRecordingStateException>(() => tail.FinishTimestampsOnEnd(pool, 1)).Reason);
        commands.Begin();
        commands.BeginTimestamps(pool, 2);
        otherCommands.Begin();
        var otherTail = Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(otherCommands);
        var wrongRecording = Assert.Throws<GpuTimestampStateException>(() => otherTail.FinishTimestampsOnEnd(pool, 1));
        Assert.Equal((GpuTimestampRefusal.WrongRecording, device.Backend, nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd)),
            (wrongRecording.Reason, wrongRecording.Backend, wrongRecording.Command));
        otherCommands.End();
        var finalIndex = Assert.Throws<GpuTimestampRangeException>(() => tail.FinishTimestampsOnEnd(pool, 0));
        Assert.Equal(GpuTimestampRefusal.FinalIndexRequired, finalIndex.Reason);
        Assert.Equal(1u, finalIndex.FinalIndex);
        Assert.Equal(2u, finalIndex.Count);
        Assert.Null(finalIndex.ActualValue);
        Assert.Equal(GpuTimestampRefusal.TailPrefixIncomplete,
            Assert.Throws<GpuTimestampStateException>(() => tail.FinishTimestampsOnEnd(pool, 1)).Reason);
        commands.WriteTimestamp(pool, 0);
        tail.FinishTimestampsOnEnd(pool, 1);
        Assert.Equal(GpuTimestampRefusal.TailAlreadyArmed,
            Assert.Throws<GpuTimestampStateException>(() => tail.FinishTimestampsOnEnd(unused, 1)).Reason);
        Assert.Equal(GpuTimestampRefusal.ManualFinalizationWhileArmed,
            Assert.Throws<GpuTimestampStateException>(() => commands.EndTimestamps(pool)).Reason);
        var writeWhileArmed = Assert.Throws<GpuTimestampStateException>(() => commands.WriteTimestamp(pool, 1));
        Assert.Equal((GpuTimestampRefusal.ManualFinalizationWhileArmed, device.Backend, nameof(IGpuCommandList.WriteTimestamp)),
            (writeWhileArmed.Reason, writeWhileArmed.Backend, writeWhileArmed.Command));
        commands.End();
        var refused = Assert.Throws<GpuTimestampArgumentException>(() => pool.TryResolve(fence, new ulong[1], out _));
        Assert.Equal((GpuTimestampRefusal.OutputTooSmall, 1, 2u), (refused.Reason, refused.SuppliedCount, refused.RequiredCount));
        using var foreignFence = new ForeignFence();
        var foreign = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => pool.TryResolve(foreignFence, new ulong[2], out _));
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, "completion"), (foreign.Reason, foreign.ParamName));
        device.Submit(commands, fence);
        device.WaitForIdle();
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, new ulong[2], out _));
    }

    [MetalTimestampFact]
    public void TimestampOwnershipRefusalsNameTheirContextAndOwners()
    {
        using var device = MetalTestProvider.CreateHeadless();
        using var other = MetalTestProvider.CreateHeadless();
        var owners = (Assert.IsType<CppMetalDevice>(device).Identity, Assert.IsType<CppMetalDevice>(other).Identity);

        using var commands = device.Factory.CreateCommandList();
        using var pool = device.Factory.CreateTimestampPool(1);
        using var foreignPool = other.Factory.CreateTimestampPool(1);
        using var foreignFence = other.Factory.CreateFence();
        commands.Begin();
        var poolRefusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => commands.BeginTimestamps(foreignPool, 1));
        Assert.Equal((GpuResourceOwnershipRefusal.DifferentDevice, "timestamp pool"), (poolRefusal.Reason, poolRefusal.Context));
        Assert.Equal(owners, (poolRefusal.ExpectedOwner, poolRefusal.ActualOwner));
        commands.BeginTimestamps(pool, 1);
        commands.WriteTimestamp(pool, 0);
        commands.EndTimestamps(pool);
        commands.End();
        var fenceRefusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => pool.TryResolve(foreignFence, new ulong[1], out _));
        Assert.Equal((GpuResourceOwnershipRefusal.DifferentDevice, "completion"), (fenceRefusal.Reason, fenceRefusal.Context));
        Assert.Equal(owners, (fenceRefusal.ExpectedOwner, fenceRefusal.ActualOwner));
    }

    [MetalCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapedBundleVariantKeepsItsConstructionIdentity(bool oversized)
    {
        string padding = oversized ? new string('x', 18_000) : "";
        string suffix = " quoted \"variant\" \\ \n \u03a9 \U0001f600 %2C; | " + padding;
        string writtenSuffix = " quoted \"variant\" \\ \n \u03a9 \U0001f600 %252C%3B %7C " + padding;
        var firstName = (Id: "a,variant=b", Variant: "c" + suffix);
        var secondName = (Id: "a", Variant: "b,variant=c" + suffix);
        var first = LoadWitnessProgram(firstName);
        var second = LoadWitnessProgram(secondName);
        string firstFlags = WitnessFlags("program=a%2Cvariant%3Db,variant=c" + writtenSuffix);
        string secondFlags = WitnessFlags("program=a,variant=b%2Cvariant%3Dc" + writtenSuffix);

        using var candidate = MetalTestProvider.CreateHeadless();
        var candidateFirst = ReadGraphicsWitness(candidate, first);
        var candidateSecond = ReadGraphicsWitness(candidate, second);
        using var again = MetalTestProvider.CreateHeadless();
        Assert.Equal(candidateFirst.Identity.PipelineSha256, ReadGraphicsWitness(again, first).Identity.PipelineSha256);

        Assert.Equal((firstFlags, secondFlags), (candidateFirst.Identity.CompilerFlags, candidateSecond.Identity.CompilerFlags));
        Assert.Equal(candidateFirst.Identity.SourceSha256, candidateSecond.Identity.SourceSha256);
        Assert.NotEqual(candidateFirst.Identity.PipelineSha256, candidateSecond.Identity.PipelineSha256);
        Assert.Equal(firstName, ReadBundleName(candidateFirst.Identity.CompilerFlags));
        Assert.Equal(secondName, ReadBundleName(candidateSecond.Identity.CompilerFlags));
        Assert.Equal(ExpectedNativeFlags(candidateFirst.Identity, oversized), candidateFirst.NativeFlags);
        Assert.Equal(ExpectedNativeFlags(candidateSecond.Identity, oversized), candidateSecond.NativeFlags);
        Assert.NotEqual(candidateFirst.NativeFlags, candidateSecond.NativeFlags);
    }

    static string WitnessFlags(string program)
    {
        var validation = MetalValidationReader.Current();
        string stage = "metal/compile;languageVersion=3.2;fastMath=1;preserveInvariance=0;khaozengine.shader-bundle/1," + program
            + ";capture=none;reflection=none;nativeCompilerVersion=unavailable;debugLayer=" + validation.DebugLayerArmed
            + ";shaderValidation=" + validation.ShaderValidationArmed + ";os=" + Environment.OSVersion.VersionString;
        return "Vertex: " + stage + " | Fragment: " + stage;
    }

    static GpuShaderProgram LoadWitnessProgram((string Id, string Variant) name)
    {
        var document = new
        {
            format = "khaoz-shader-bundle", version = 3, slangc = "2026.23",
            programs = new[] { new {
                id = name.Id, variant = name.Variant, kind = "graphics", vertexPreciseMath = false, bindings = Array.Empty<object>(),
                vertex = new { entryPoint = "triangle", spirv = "AwIjBw==", msl = "vertex float4 triangle() { return float4(0, 0, 0, 1); }", hlsl = "vertex" },
                fragment = new { entryPoint = "shade", spirv = "AwIjBw==", msl = "fragment float4 shade() { return float4(1); }", hlsl = "fragment" },
            } },
        };
        using var json = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(document));
        return GpuShaderBundle.Load(json, "escaped-witness").Get(name.Id, name.Variant);
    }

    static (GpuPipelineConstructionIdentity Identity, string? NativeFlags) ReadGraphicsWitness(IGpuDevice device, GpuShaderProgram program)
    {
        using IGpuShaderSet shaders = device.Factory.CreateShaders(program);
        using IGpuPipeline pipeline = device.Factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, false),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = new(null, GpuPixelFormat.R8G8B8A8UNorm),
        });
        var identity = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
        Assert.Equal(GpuDiagnosticStatus.Available, identity.PipelineSha256.Status);
        return (identity, (pipeline as CppMetalDiagnosticPipeline)?.ReadNativeCompilerFlagsForTests());
    }

    static (string Id, string Variant) ReadBundleName(string flags)
    {
        const string marker = "khaozengine.shader-bundle/1,program=";
        int start = flags.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        string fields = flags[(start + marker.Length)..].Split(';', 2)[0];
        var pair = fields.Split(",variant=", 2, StringSplitOptions.None);
        Assert.Equal(2, pair.Length);
        return (Uri.UnescapeDataString(pair[0]), Uri.UnescapeDataString(pair[1]));
    }

    static string ExpectedNativeFlags(GpuPipelineConstructionIdentity identity, bool oversized)
        => oversized ? "metal.compiler-flags.sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.CompilerFlags)))
            : identity.CompilerFlags;

    [MetalCandidateFact]
    public void DisposedDeviceRevokesFactoryAdmission()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuResourceFactory factory = device.Factory;
        device.Dispose();
        Assert.Throws<ObjectDisposedException>(() => factory.CreateFence());
    }

    [MetalCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposedCompiledFactoryRevokesAdmission(bool compute)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        Action create = CompiledRequest(device.Factory, compute);
        device.Dispose();
        Assert.Throws<ObjectDisposedException>(create);
    }

    [MetalCandidateFact]
    public void UndeclaredFragmentTextureReportsItsMetalArgument()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var program = new GpuShaderProgram("undeclared-fragment-texture", "", false,
            new GpuShaderStageCode("triangle", ReadOnlyMemory<byte>.Empty, """
                #include <metal_stdlib>
                using namespace metal;
                vertex float4 triangle() { return float4(0, 0, 0, 1); }
                """, ""),
            new GpuShaderStageCode("shade", ReadOnlyMemory<byte>.Empty, """
                #include <metal_stdlib>
                using namespace metal;
                fragment float4 shade(texture2d<float> color [[texture(5)]]) { return color.read(uint2(0)); }
                """, ""), []);
        using IGpuShaderSet shaders = device.Factory.CreateShaders(program);
        var description = new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: true, scissorTestEnabled: false),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = new(null, GpuPixelFormat.R8G8B8A8UNorm),
        };

        var refusal = Assert.Throws<ShaderValidationArgumentException>(() => device.Factory.CreateGraphicsPipeline(description));
        Assert.Equal(ShaderValidationRefusal.MetalBindingIndexInvalid, refusal.Reason);
        Assert.Equal(GpuShaderStages.Fragment, refusal.Stage);
        Assert.Equal(1u, refusal.MetalNamespace);
        Assert.Equal(5u, refusal.MetalIndex);
        Assert.Null(refusal.Set);
        Assert.Null(refusal.Binding);
    }

    static Action CompiledRequest(IGpuResourceFactory factory, bool compute)
    {
        if (compute)
        {
            var program = Render3DShaderBundle.GetCompute("ocean.row", "n32");
            return () => factory.CreateComputeShader(program);
        }

        var graphics = Render3DShaderBundle.Get("post.blit");
        return () => factory.CreateShaders(graphics);
    }

    [MetalCandidateFact]
    public void CandidateRejectsAMissingCocoaHandle()
    {
        IGpuBackendProvider provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        var failure = Assert.Throws<MetalBackendCreationArgumentException>(() =>
            provider.CreateForWindow(new(new(GpuWindowKind.Cocoa, IntPtr.Zero), 8, 8, false)));
        Assert.Equal(MetalBackendCreationRefusal.WindowHandleMissing, failure.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, failure.WindowKind);
        Assert.Equal("window", failure.ParamName);
    }

    [MetalCandidateTheory]
    [InlineData(MetalDeviceSelection.EnvVarName, "0", 1)]
    [InlineData(MetalDeviceSelection.EnvVarName, "99", 1)]
    [InlineData(MetalDeviceSelection.EnvVarName, "a-gpu-this-machine-does-not-have", 1)]
    [InlineData(MetalFramesInFlight.EnvVarName, "2", 0)]
    [InlineData(MetalFramesInFlight.EnvVarName, "99", 1)]
    public void AnUnusableSettingWarnsOnceAndTheDefaultOpens(string variable, string value, int warnings)
    {
        var provider = Assert.IsType<CppMetalProvider>(GpuBackendProviders.Require(GpuBackendKind.MetalNative));
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, null);
        try
        {
            var expected = OpenAndCountWarnings(provider);
            Environment.SetEnvironmentVariable(variable, value);
            using (var probe = new LogCapture())
            {
                Assert.True(provider.IsSupported());
                Assert.Empty(probe.Entries);
            }

            var actual = OpenAndCountWarnings(provider);
            Assert.Equal((expected.Device, expected.Headless + warnings, expected.Windowed + warnings), actual);
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    static unsafe (string Device, int Headless, int Windowed) OpenAndCountWarnings(CppMetalProvider provider)
    {
        string name;
        int headless;
        using (var log = new LogCapture())
        {
            using IGpuDevice device = provider.CreateHeadless().Device;
            name = device.Capabilities.DeviceName;
            headless = log.Count(LogLevel.Warn);
        }

        // The native open is replaced by a refusal, so no window appears.
        var host = new GpuWindowHostRequest(new(new(GpuWindowKind.Cocoa, 7), 320, 240, false));
        using var windowed = new LogCapture();
        var refusal = Assert.Throws<MetalBackendCreationArgumentException>(() =>
            CppMetalWindowedDevice.OpenFixture(in host, (_, _, refused) =>
            {
                *refused = new() { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD };
                return (int)khaoz_status_code.KHAOZ_ERROR_WRONG_OWNER;
            }));
        Assert.Equal(MetalBackendCreationRefusal.WindowOwnerThreadRequired, refusal.Reason);
        return (name, headless, windowed.Count(LogLevel.Warn));
    }

    [MetalCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ValidationRequestIsCheckedAgainstTheLaunchEnvironment(bool armed)
        => NativeTestProcess.Run(typeof(MetalCandidateRefusalTests).Assembly, new Dictionary<string, string?>
        {
            [MetalValidation.EnvVarName] = "on",
            [MetalValidation.DebugLayerVar] = armed ? "1" : null,
            [MetalValidation.ShaderValidationVar] = null,
            [MetalValidation.CaptureEnabledVar] = null,
            [MetalDeviceSelection.EnvVarName] = null,
            [MetalFramesInFlight.EnvVarName] = null,
        }, null, "metal-validation-report", armed ? "armed" : "unarmed");

    internal static int VerifyValidationReport(bool armed)
    {
        var provider = new CppMetalProvider();
        using (var log = new LogCapture())
        {
            using var device = provider.CreateHeadless().Device;
            Assert.Equal(armed ? (0, 2) : (1, 1), (log.Count(LogLevel.Warn), log.Count(LogLevel.Info)));
        }
        var (_, headless, windowed) = OpenAndCountWarnings(provider);
        Assert.Equal(headless, windowed);
        return 0;
    }

    [MetalCandidateFact]
    [SupportedOSPlatform("macos")]
    public void DiagnosticSettingsFreezeTheRequestedEvidence()
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(
            GpuBackendProviders.Require(GpuBackendKind.MetalNative));
        var request = new GpuPipelineDiagnosticRequest(true, false);
        var settings = provider.ResolveHeadlessSettings(request);
        using var device = provider.CreateHeadless(settings).Device;
        var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(device).DiagnosticConfiguration;
        Assert.Equal(request, configuration.Requested);
        Assert.True(configuration.CompilerMetadataEnabled);
        Assert.False(configuration.RuntimeInvocationsEnabled);
        Assert.Throws<NotSupportedException>(() => settings.WithDiagnostics(new(false, true)));

        var replaySettings = settings.WithDiagnostics(new(false, false)).WithAdapter(configuration.AdapterKey);
        using var replay = provider.CreateHeadless(replaySettings).Device;
        var replayConfiguration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(replay).DiagnosticConfiguration;
        Assert.Equal(configuration.AdapterKey, replayConfiguration.AdapterKey);
        Assert.Equal(configuration.ValidationEnabled, replayConfiguration.ValidationEnabled);
        Assert.False(replayConfiguration.CompilerMetadataEnabled);
        var pinned = Assert.Throws<MetalBackendCreationStateException>(() =>
            provider.CreateHeadless(settings.WithAdapter("registry:absent")));
        Assert.Equal(MetalBackendCreationRefusal.PinnedAdapterUnavailable, pinned.Reason);
        Assert.Equal("registry:absent", pinned.AdapterKey);

        var program = ComputePreciseMathGpuTests.Program(precise: true);
        using var layout = device.Factory.CreateResourceLayout(ComputePreciseMathGpuTests.Layout);
        using var shader = device.Factory.CreateComputeShader(program);
        using var pipeline = device.Factory.CreateComputePipeline(new(shader, layout));
        var diagnostics = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline);
        var identity = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
        var report = diagnostics.ReadCompilerReport();
        Assert.Equal(GpuDiagnosticStatus.Unsupported, report.Status);
        Assert.Equal(identity, report.Identity);
        var executable = Assert.Single(report.Executables);
        Assert.Equal(GpuDiagnosticStatus.Unsupported, executable.PhysicalRegisters.Status);
        Assert.Equal(GpuDiagnosticProvenance.HardwareLimit, executable.ExecutionWidth.Provenance);
        Assert.Equal(GpuDiagnosticStatus.Available, executable.ExecutionWidth.Status);
        var (width, maximum) = PinnedMetalAdapter.ReadLimits(program);
        var limits = (Limit(width, "threadExecutionWidth"), Limit(maximum, "maxTotalThreadsPerThreadgroup"));
        Assert.Equal(limits, ComputeLimits(executable));
        var advertised = AdvertisedCounters(PinnedMetalAdapter.Read());
        Assert.Equal(advertised, executable.Statistics.Select(CounterIdentity));

        var disabled = ReadDiagnosticEvidence(replay, program);
        Assert.Empty(disabled.Statistics);
        Assert.Equal(limits, ComputeLimits(disabled));

        using var ordinary = MetalTestProvider.CreateHeadless();
        var ordinaryEvidence = ReadDiagnosticEvidence(ordinary, program);
        Assert.Equal(executable.Statistics.Select(CounterIdentity), ordinaryEvidence.Statistics.Select(CounterIdentity));

        pipeline.Dispose();
        Assert.Equal(GpuDiagnosticStatus.Invalid, diagnostics.ReadCompilerReport().Status);
        Assert.Equal(identity, diagnostics.ReadCompilerReport().Identity);
    }

    static (string, GpuDiagnosticStatus, GpuDiagnosticProvenance, GpuDiagnosticValue?) CounterIdentity(GpuPipelineStatistic statistic)
        => (statistic.Name, statistic.Metric.Status, statistic.Metric.Provenance, statistic.Metric.Value);

    static (GpuDiagnosticMetric, GpuDiagnosticMetric) ComputeLimits(GpuPipelineExecutableReport executable)
        => (executable.ExecutionWidth, executable.MaximumThreadsPerGroup);

    static GpuDiagnosticMetric Limit(ulong threads, string property) => new(new(GpuDiagnosticValueType.UInt64, UInt64: threads),
        "threads", "MTLComputePipelineState." + property, GpuDiagnosticStatus.Available, null, GpuDiagnosticProvenance.HardwareLimit);

    [SupportedOSPlatform("macos")]
    static IEnumerable<(string, GpuDiagnosticStatus, GpuDiagnosticProvenance, GpuDiagnosticValue?)> AdvertisedCounters(
        PinnedMetalAdapter adapter)
    {
        var yes = new GpuDiagnosticValue(GpuDiagnosticValueType.Boolean, Boolean: true);
        yield return adapter.TakesTimestamps
            ? ("timestamp-counters-usable", GpuDiagnosticStatus.Available, GpuDiagnosticProvenance.HardwareLimit, yes)
            : ("timestamp-counters-usable", GpuDiagnosticStatus.Unsupported, GpuDiagnosticProvenance.HardwareLimit, null);
        foreach (string name in adapter.Counters)
            yield return (name, GpuDiagnosticStatus.Available, GpuDiagnosticProvenance.HardwareLimit, yes);
    }

    static GpuPipelineExecutableReport ReadDiagnosticEvidence(IGpuDevice device, GpuComputeProgram program)
    {
        using var layout = device.Factory.CreateResourceLayout(ComputePreciseMathGpuTests.Layout);
        using var shader = device.Factory.CreateComputeShader(program);
        using var pipeline = device.Factory.CreateComputePipeline(new(shader, layout));
        var report = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline).ReadCompilerReport();
        Assert.Equal(GpuDiagnosticStatus.Unsupported, report.Status);
        return Assert.Single(report.Executables);
    }

    [MetalCandidateFact]
    public void ForeignDiagnosticSettingsUseTheBackendArgumentContract()
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(
            GpuBackendProviders.Require(GpuBackendKind.MetalNative));
        var failure = Assert.Throws<GpuBackendCreationArgumentException>(() => provider.CreateHeadless(null!));
        Assert.Equal(GpuBackendCreationRefusal.ForeignDiagnosticSettings, failure.Reason);
        Assert.Equal("settings", failure.ParamName);
        Assert.Equal(GpuBackendKind.MetalNative, failure.ExpectedBackend);
    }

    internal static string? SkipReason() =>
        MetalTestProvider.RunsCpp && GpuBackendSelector.Select() == GpuBackendKind.MetalNative
            ? GpuTestGate.SkipReason()
            : "Requires the C++ Metal provider on the Metal backend.";
}

sealed class MetalCandidateFactAttribute : FactAttribute
{
    public MetalCandidateFactAttribute() => Skip = MetalCandidateRefusalTests.SkipReason();
}

sealed class MetalTimestampFactAttribute : FactAttribute
{
    static readonly Lazy<bool> Unsupported = new(() =>
    {
        using var unobserved = MetalDeviceObservation.Use(null);
        try
        {
            using var device = MetalTestProvider.CreateHeadless();
            return !device.Capabilities.SupportsTimestamps;
        }
        catch (Exception)
        {
            return false; // A broken device fails in the test, never as a skip.
        }
    });

    public MetalTimestampFactAttribute()
        => Skip = MetalCandidateRefusalTests.SkipReason() ?? (Unsupported.Value
            ? "This GPU has no timestamp counters. The test runs on a physical Mac." : null);
}

sealed class MetalCandidateTheoryAttribute : TheoryAttribute
{
    public MetalCandidateTheoryAttribute() => Skip = MetalCandidateRefusalTests.SkipReason();
}
