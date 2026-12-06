using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.TestKit;
using Xunit;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalCandidateRefusalTests
{
    [MetalCandidateTheory]
    [InlineData(nameof(IGpuResourceFactory.CreateShadersFromSpirv), GraphicsShaderNotImplemented)]
    [InlineData(nameof(IGpuResourceFactory.CreateComputeShaderFromSpirv), ComputeNotImplemented)]
    public void UnimplementedOperationReportsItsFamilyAndCommand(string command, MetalCandidateOperationRefusal reason)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        Action operation = command switch
        {
            nameof(IGpuResourceFactory.CreateShadersFromSpirv) => () => device.Factory.CreateShadersFromSpirv("", ""),
            nameof(IGpuResourceFactory.CreateComputeShaderFromSpirv) => () => device.Factory.CreateComputeShaderFromSpirv(""),
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };
        var refusal = Assert.Throws<MetalCandidateOperationUnsupportedException>(operation);
        Assert.Equal((reason, command, GpuBackendKind.MetalNative), (refusal.Reason, refusal.Command, refusal.Backend));
    }

    [MetalCandidateFact]
    public void TimestampCapabilityAgreesWithPoolAdmission()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        using var withoutObservation = MetalDeviceObservation.Use(null);
        using IGpuDevice control = new MetalBackendProvider().CreateHeadless().Device;
        Assert.Equal(control.Capabilities.SupportsTimestamps, device.Capabilities.SupportsTimestamps);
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

    [MetalCandidateFact]
    public void TimestampTailRefusalsLeaveTheRecordingAdmitted()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        if (!device.Capabilities.SupportsTimestamps) return;
        using var pool = device.Factory.CreateTimestampPool(2);
        using var unused = device.Factory.CreateTimestampPool(2);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        var tail = Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands);
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording,
            Assert.Throws<GpuRecordingStateException>(() => tail.FinishTimestampsOnEnd(pool, 1)).Reason);
        commands.Begin();
        commands.BeginTimestamps(pool, 2);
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
        commands.End();
        var refused = Assert.Throws<GpuTimestampArgumentException>(() => pool.TryResolve(fence, new ulong[1], out _));
        Assert.Equal((GpuTimestampRefusal.OutputTooSmall, 1, 2u), (refused.Reason, refused.SuppliedCount, refused.RequiredCount));
        device.Submit(commands, fence);
        device.WaitForIdle();
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, new ulong[2], out _));
    }

    [MetalCandidateFact]
    public void TimestampOwnershipReportsControlContextsAndCandidateOwners()
    {
        using var candidate = MetalTestProvider.CreateHeadless();
        using var otherCandidate = MetalTestProvider.CreateHeadless();
        using var withoutObservation = MetalDeviceObservation.Use(null);
        var controlProvider = new MetalBackendProvider();
        using var control = controlProvider.CreateHeadless().Device;
        using var otherControl = controlProvider.CreateHeadless().Device;
        if (!control.Capabilities.SupportsTimestamps) return;

        var expected = ReadTimestampOwnershipRefusals(control, otherControl);
        var actual = ReadTimestampOwnershipRefusals(candidate, otherCandidate);
        Assert.Equal(("timestamp pool", "completion"), (expected.Pool.Context, expected.Fence.Context));
        Assert.Equal((expected.Pool.Context, expected.Fence.Context), (actual.Pool.Context, actual.Fence.Context));
        var owner = Assert.IsType<CppMetalDevice>(candidate).Identity;
        var other = Assert.IsType<CppMetalDevice>(otherCandidate).Identity;
        Assert.Equal((owner, other), (actual.Pool.ExpectedOwner, actual.Pool.ActualOwner));
        Assert.Equal((owner, other), (actual.Fence.ExpectedOwner, actual.Fence.ActualOwner));
    }

    static (GpuResourceOwnershipArgumentException Pool, GpuResourceOwnershipArgumentException Fence)
        ReadTimestampOwnershipRefusals(IGpuDevice device, IGpuDevice other)
    {
        using var commands = device.Factory.CreateCommandList();
        using var pool = device.Factory.CreateTimestampPool(1);
        using var foreignPool = other.Factory.CreateTimestampPool(1);
        using var foreignFence = other.Factory.CreateFence();
        commands.Begin();
        var poolRefusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => commands.BeginTimestamps(foreignPool, 1));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, poolRefusal.Reason);
        commands.BeginTimestamps(pool, 1);
        commands.WriteTimestamp(pool, 0);
        commands.EndTimestamps(pool);
        commands.End();
        var fenceRefusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => pool.TryResolve(foreignFence, new ulong[1], out _));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, fenceRefusal.Reason);
        return (poolRefusal, fenceRefusal);
    }

    [MetalCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapedBundleVariantKeepsItsConstructionIdentity(bool oversized)
    {
        const string id = "witness\"program";
        string variant = "quoted \"variant\" \\ \n \u03a9 \U0001f600";
        if (oversized) variant += new string('x', 18_000);
        var document = new
        {
            format = "khaoz-shader-bundle", version = 3, slangc = "2026.23",
            programs = new[] { new {
                id, variant, kind = "graphics", vertexPreciseMath = false, bindings = Array.Empty<object>(),
                vertex = new { entryPoint = "triangle", spirv = "AwIjBw==", msl = "vertex float4 triangle() { return float4(0, 0, 0, 1); }", hlsl = "vertex" },
                fragment = new { entryPoint = "shade", spirv = "AwIjBw==", msl = "fragment float4 shade() { return float4(1); }", hlsl = "fragment" },
            } },
        };
        using var json = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(document));
        var program = GpuShaderBundle.Load(json, "escaped-witness").Get(id, variant);
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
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
        Assert.Contains(id, identity.CompilerFlags, StringComparison.Ordinal);
        Assert.Contains(variant, identity.CompilerFlags, StringComparison.Ordinal);
    }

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
    public void CandidateCannotCreateACocoaDevice()
    {
        IGpuBackendProvider provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        var failure = Assert.Throws<MetalBackendCreationUnsupportedException>(() =>
            provider.CreateForWindow(new(new(GpuWindowKind.Cocoa, IntPtr.Zero), 8, 8, false)));
        Assert.Equal(MetalBackendCreationRefusal.CandidateHeadlessOnly, failure.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, failure.WindowKind);
        Assert.Equal(GpuBackendKind.MetalNative, failure.Backend);
    }

    [MetalCandidateFact]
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
        Assert.Contains(executable.Statistics, statistic => statistic.Name == "timestamp-counters-usable");

        using var withoutObservation = MetalDeviceObservation.Use(null);
        using var control = new MetalBackendProvider().CreateHeadless(settings.WithAdapter(configuration.AdapterKey)).Device;
        using var controlLayout = control.Factory.CreateResourceLayout(ComputePreciseMathGpuTests.Layout);
        using var controlShader = control.Factory.CreateComputeShader(program);
        using var controlPipeline = control.Factory.CreateComputePipeline(new(controlShader, controlLayout));
        var controlReport = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(controlPipeline).ReadCompilerReport();
        var controlExecutable = Assert.Single(controlReport.Executables);
        Assert.Equal(controlReport.Status, report.Status);
        Assert.Equal(controlExecutable.ExecutionWidth, executable.ExecutionWidth);
        Assert.Equal(controlExecutable.MaximumThreadsPerGroup, executable.MaximumThreadsPerGroup);
        Assert.Equal(controlExecutable.Statistics.Select(CounterIdentity), executable.Statistics.Select(CounterIdentity));

        using var controlReplay = new MetalBackendProvider().CreateHeadless(replaySettings).Device;
        var disabledControl = ReadDiagnosticEvidence(controlReplay, program);
        var disabledCandidate = ReadDiagnosticEvidence(replay, program);
        Assert.Empty(disabledControl.Statistics);
        Assert.Empty(disabledCandidate.Statistics);
        Assert.Equal(controlExecutable.ExecutionWidth, disabledControl.ExecutionWidth);
        Assert.Equal(disabledControl.ExecutionWidth, disabledCandidate.ExecutionWidth);
        Assert.Equal(controlExecutable.MaximumThreadsPerGroup, disabledControl.MaximumThreadsPerGroup);
        Assert.Equal(disabledControl.MaximumThreadsPerGroup, disabledCandidate.MaximumThreadsPerGroup);

        using var ordinary = MetalTestProvider.CreateHeadless();
        var ordinaryEvidence = ReadDiagnosticEvidence(ordinary, program);
        Assert.Equal(executable.Statistics.Select(CounterIdentity), ordinaryEvidence.Statistics.Select(CounterIdentity));

        pipeline.Dispose();
        Assert.Equal(GpuDiagnosticStatus.Invalid, diagnostics.ReadCompilerReport().Status);
        Assert.Equal(identity, diagnostics.ReadCompilerReport().Identity);
    }

    static (string, GpuDiagnosticStatus, GpuDiagnosticProvenance, GpuDiagnosticValue?) CounterIdentity(GpuPipelineStatistic statistic)
        => (statistic.Name, statistic.Metric.Status, statistic.Metric.Provenance, statistic.Metric.Value);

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
        MetalTestProvider.IsCandidate && Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") == "metal-native"
            ? GpuTestGate.SkipReason()
            : "Requires the explicitly selected Metal candidate.";
}

sealed class MetalCandidateFactAttribute : FactAttribute
{
    public MetalCandidateFactAttribute() => Skip = MetalCandidateRefusalTests.SkipReason();
}

sealed class MetalCandidateTheoryAttribute : TheoryAttribute
{
    public MetalCandidateTheoryAttribute() => Skip = MetalCandidateRefusalTests.SkipReason();
}
