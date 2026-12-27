using System;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void PinnedAdapterResolvesCompletedFrameTimestamps()
    {
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        var settings = provider.ResolveHeadlessSettings(new(false, false));
        using var selected = Assert.IsType<CppGpuDevice>(provider.CreateHeadless(settings).Device);
        string adapter = selected.DiagnosticConfiguration.AdapterKey;
        using var device = Assert.IsType<CppGpuDevice>(provider.CreateHeadless(settings.WithAdapter(adapter)).Device);
        Assert.Equal(adapter, device.DiagnosticConfiguration.AdapterKey);
        using var pool = device.Factory.CreateTimestampPool(3);
        using var fence = device.Factory.CreateFence();
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.BeginTimestamps(pool, 3);
        commands.WriteTimestamp(pool, 0);
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.Black);
        commands.WriteTimestamp(pool, 1);
        commands.ClearColorTarget(0, Color.White);
        Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(pool, 2);
        commands.End();

        ulong[] ticks = [37, 41, 43, 47];
        Assert.Equal(GpuTimestampStatus.Pending, pool.TryResolve(fence, ticks, out double period));
        Assert.Equal(0d, period);
        Assert.Equal(new ulong[] { 37, 41, 43, 47 }, ticks);
        device.Submit(commands, fence);
        device.WaitForIdle();
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, ticks, out period));
        Assert.Equal(0ul, ticks[0]);
        Assert.True(ticks[2] >= ticks[1]);
        Assert.Equal(47ul, ticks[3]);
        Assert.True(double.IsFinite(period) && period > 0d);
        ulong[] repeated = [0, 0, 0, 47];
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, repeated, out double repeatedPeriod));
        Assert.Equal(ticks, repeated);
        Assert.Equal(period, repeatedPeriod);
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(nameof(IGpuResourceFactory.CreateTimestampPool))]
    [InlineData(nameof(IGpuCommandList.BeginTimestamps))]
    [InlineData(nameof(IGpuCommandList.WriteTimestamp))]
    [InlineData(nameof(IGpuCommandList.EndTimestamps))]
    [InlineData(nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd))]
    public void TimestampRefusalIdentifiesTheOperationAndBackend(string operation)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DisableTimestamps);
        using var device = Open();
        Assert.False(device.Capabilities.SupportsTimestamps);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        Action query = operation switch
        {
            nameof(IGpuResourceFactory.CreateTimestampPool) => () => device.Factory.CreateTimestampPool(1),
            nameof(IGpuCommandList.BeginTimestamps) => () => commands.BeginTimestamps(null!, 1),
            nameof(IGpuCommandList.WriteTimestamp) => () => commands.WriteTimestamp(null!, 0),
            nameof(IGpuCommandList.EndTimestamps) => () => commands.EndTimestamps(null!),
            nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd) => () =>
                Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(null!, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown timestamp operation."),
        };
        var refusal = Assert.Throws<GpuTimestampUnsupportedException>(query);
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(operation, refusal.Command);
        commands.End();
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void UnsupportedTimestampQueueRefusesBeforePoolOwnership()
    {
        using var fixture = new CandidateFixture();
        using var other = Open();
        using var pool = other.Factory.CreateTimestampPool(1);
        fixture.Invoke(CandidateFixture.Command.DisableTimestamps);
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var refusal = Assert.Throws<GpuTimestampUnsupportedException>(() => commands.BeginTimestamps(pool, 1));
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(nameof(IGpuCommandList.BeginTimestamps), refusal.Command);
        AssertNativeTimestampSupportPrecedesOwnership(device, commands, pool);
        commands.End();
    }

    static unsafe void AssertNativeTimestampSupportPrecedesOwnership(IGpuDevice device, IGpuCommandList commands,
        IGpuTimestampPool pool)
    {
        var request = new khaoz_gpu_timestamp_command_desc
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_command_desc),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
            pool = Assert.IsType<CppGpuTimestampPool>(pool).Handle,
            operation = (uint)khaoz_gpu_timestamp_operation.KHAOZ_GPU_TIMESTAMP_BEGIN,
            value = 1,
        };
        khaoz_gpu_refusal refusal;
        Assert.NotEqual(0, KhaozNative.khaoz_gpu_commands_timestamps(Assert.IsType<CppGpuDevice>(device).Handle,
            Assert.IsType<CppGpuCommands>(commands).Handle, &request, &refusal));
        Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE, refusal.reason);
    }

    [NativeFact]
    public void TimestampTailRefusalsLeaveTheRecordingAdmitted()
    {
        using var device = Open();
        using var pool = device.Factory.CreateTimestampPool(2);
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
        Assert.Equal(GpuTimestampRefusal.TailPrefixIncomplete,
            Assert.Throws<GpuTimestampStateException>(() => tail.FinishTimestampsOnEnd(pool, 1)).Reason);
        commands.WriteTimestamp(pool, 0);
        tail.FinishTimestampsOnEnd(pool, 1);
        Assert.Equal(GpuTimestampRefusal.TailAlreadyArmed,
            Assert.Throws<GpuTimestampStateException>(() => tail.FinishTimestampsOnEnd(pool, 1)).Reason);
        Assert.Equal(GpuTimestampRefusal.ManualFinalizationWhileArmed,
            Assert.Throws<GpuTimestampStateException>(() => commands.EndTimestamps(pool)).Reason);
        var writeWhileArmed = Assert.Throws<GpuTimestampStateException>(() => commands.WriteTimestamp(pool, 1));
        Assert.Equal((GpuTimestampRefusal.ManualFinalizationWhileArmed, device.Backend, nameof(IGpuCommandList.WriteTimestamp)),
            (writeWhileArmed.Reason, writeWhileArmed.Backend, writeWhileArmed.Command));
        commands.End();
        var refused = Assert.Throws<GpuTimestampArgumentException>(() => pool.TryResolve(fence, new ulong[1], out _));
        Assert.Equal((GpuTimestampRefusal.OutputTooSmall, 1, 2u),
            (refused.Reason, refused.SuppliedCount, refused.RequiredCount));
        using var foreignFence = new ForeignFence();
        var foreign = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => pool.TryResolve(foreignFence, new ulong[2], out _));
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, "completion"), (foreign.Reason, foreign.ParamName));
        device.Submit(commands, fence);
        device.WaitForIdle();
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, new ulong[2], out _));
        AssertValidated(device);
    }

    [NativeFact]
    public void DisposingAnArmedRecordingLeavesItsPoolUnresolved()
    {
        using var device = Open();
        using var pool = device.Factory.CreateTimestampPool(1);
        var abandoned = device.Factory.CreateCommandList();
        abandoned.Begin();
        abandoned.BeginTimestamps(pool, 1);
        Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(abandoned).FinishTimestampsOnEnd(pool, 0);
        abandoned.Dispose();

        using var next = device.Factory.CreateCommandList();
        next.Begin();
        Assert.Equal(GpuTimestampRefusal.UnresolvedBatch,
            Assert.Throws<GpuTimestampStateException>(() => next.BeginTimestamps(pool, 1)).Reason);
        next.End();
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void FinishedTailReportsTimestampDeviceLossWithoutPublishingTicks()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var pool = device.Factory.CreateTimestampPool(1);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        commands.Begin();
        commands.BeginTimestamps(pool, 1);
        Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(pool, 0);
        commands.End();
        fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        device.Submit(commands, fence);
        Assert.True(device.Diagnostics.IsDeviceLost);

        ulong[] ticks = [37];
        var refusal = Assert.Throws<GpuTimestampStateException>(() => pool.TryResolve(fence, ticks, out _));
        Assert.Equal(GpuTimestampRefusal.TimestampDeviceUnavailable, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(37ul, ticks[0]);
        AssertValidated(device);
    }

    [NativeFact]
    public void ComputePipelineDiagnosticRefusalIdentifiesTheRead()
    {
        using var device = Open();
        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute: true);
        var read = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline);
        var refusal = Assert.Throws<VulkanFeatureException>(() => read.ReadCompilerReport());
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(nameof(IGpuPipelineDiagnostics.ReadCompilerReport), refusal.FeatureName);
        Assert.Equal(device.Capabilities.DeviceName, refusal.DeviceName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, refusal.DiagnosticReason);
        Assert.Equal(pipeline.Handle, refusal.PipelineHandle);
    }

    [NativeFact]
    public void PipelineDiagnosticReadReportsCaptureWasNotRequested()
    {
        using var device = Open();
        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute: false);
        var read = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline);
        var report = read.ReadCompilerReport();
        Assert.Equal(GpuDiagnosticStatus.Unsupported, report.Status);
        Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.NotRequested), report.Reason);
        Assert.Empty(report.Executables);
        Assert.Same(Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity,
            report.Identity);
    }

    [NativeTheory]
    [InlineData(null, false)]
    [InlineData("1", true)]
    public unsafe void OrdinaryCreationHonoursTheStatisticsVariable(string? value, bool requested)
    {
        uint windowFeatures = uint.MaxValue;
        var provider = new CppVulkanProvider(createWindow: (request, _, refusal) =>
        {
            windowFeatures = request->startup.diagnostic_features;
            *refusal = new() { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD };
            return (int)khaoz_status_code.KHAOZ_ERROR_WRONG_OWNER;
        });
        string? previous = Environment.GetEnvironmentVariable(VulkanPipelineDiagnostics.EnvVarName);
        Environment.SetEnvironmentVariable(VulkanPipelineDiagnostics.EnvVarName, value);
        try
        {
            using var device = provider.CreateHeadless().Device;
            var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(device).DiagnosticConfiguration;
            Assert.Equal(new GpuPipelineDiagnosticRequest(requested, false), configuration.Requested);
            var report = ReadGraphicsReport(device, LoadCompiledProgram());
            Assert.Equal(requested, report.Reason != nameof(GpuDiagnosticAvailabilityReason.NotRequested));

            using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal);
            Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
                provider.CreateForWindow(new(new(GpuWindowKind.Wayland, 7, 9), 320, 240, true)));
            Assert.Equal(requested ? (uint)khaoz_gpu_diagnostic_feature.KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA : 0u, windowFeatures);
        }
        finally { Environment.SetEnvironmentVariable(VulkanPipelineDiagnostics.EnvVarName, previous); }
    }

    [NativeFact]
    public void FrozenCompilerCaptureFollowsThePinnedAdapter()
    {
        var request = new GpuPipelineDiagnosticRequest(true, false);
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        using var device = Assert.IsType<CppGpuDevice>(provider.CreateHeadless(provider.ResolveHeadlessSettings(request)).Device);
        var configuration = device.DiagnosticConfiguration;
        var adapter = PinnedVulkanAdapter.Read(configuration.AdapterKey);
        Assert.Equal(request, configuration.Requested);
        Assert.Equal("VkPhysicalDeviceProperties.driverVersion=" + adapter.DriverVersion, configuration.Driver);
        Assert.True(configuration.ValidationEnabled);
        Assert.False(configuration.RuntimeInvocationsEnabled);
        Assert.Equal((adapter.ReportsExecutables, adapter.ReportsExecutables, adapter.ReportsExecutables),
            (configuration.PipelineStatisticsSupported, configuration.PipelineExecutableFeatureEnabled, configuration.CompilerMetadataEnabled));
        // VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR
        Assert.Equal(adapter.ReportsExecutables ? 0x80u : 0u, configuration.PipelineCaptureFlags);

        var report = ReadGraphicsReport(device, LoadCompiledProgram());
        int statistics = report.Executables.Sum(row => row.Statistics.Length);
        output.WriteLine($"pipeline executables: feature={adapter.ReportsExecutables} status={report.Status} "
            + $"executables={report.Executables.Length} statistics={statistics}");
        if (adapter.ReportsExecutables)
        {
            Assert.Equal(GpuDiagnosticStatus.Available, report.Status);
            Assert.True(statistics > 0);
        }
        else
        {
            Assert.Equal((GpuDiagnosticStatus.Unsupported, nameof(GpuDiagnosticAvailabilityReason.DeviceUnsupported)),
                (report.Status, report.Reason));
            Assert.Empty(report.Executables);
        }
        AssertValidated(device);
    }

    static GpuPipelineCompilerReport ReadGraphicsReport(IGpuDevice device, GpuShaderProgram program)
    {
        using var shaders = device.Factory.CreateShaders(program);
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        var witness = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
        var report = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline).ReadCompilerReport();
        Assert.Equal(witness.PipelineSha256, report.Identity.PipelineSha256);
        Assert.Equal(witness.DiagnosticConfigurationSha256, report.Identity.DiagnosticConfigurationSha256);
        return report;
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(false)]
    [InlineData(true)]
    public void ExecutableMetadataRequiresTheFeatureAndKeepsItsWitness(bool feature)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(feature ? CandidateFixture.Command.AdvertisePipelineExecutables
            : CandidateFixture.Command.OmitPipelineExecutableFeature);
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        var baseline = provider.ResolveHeadlessSettings(new(false, false));
        using var device = provider.CreateHeadless(baseline.WithDiagnostics(new(true, false))).Device;
        var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(device).DiagnosticConfiguration;
        Assert.Equal(feature, configuration.PipelineStatisticsSupported);
        Assert.Equal(feature, configuration.CompilerMetadataEnabled);
        Assert.Equal(feature, configuration.PipelineExecutableFeatureEnabled);
        var native = Assert.IsType<CppGpuDevice>(device);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var witness = pipeline.ConstructionIdentity;
        VerifyNativeWitness(native, pipeline, witness);
        var report = pipeline.ReadCompilerReport();
        Assert.Equal(witness.DiagnosticConfigurationSha256, report.Identity.DiagnosticConfigurationSha256);
        Assert.Equal(witness.PipelineSha256, report.Identity.PipelineSha256);

        if (feature)
        {
            Assert.Equal(GpuDiagnosticStatus.Available, report.Status);
            var vertex = Assert.Single(report.Executables, row => row.Stage == "VertexBit");
            var statistic = Assert.Single(vertex.Statistics);
            Assert.Equal("raw \"counter\"", statistic.Name);
            Assert.Equal("driver\nvalue", statistic.Description);
            Assert.Equal(GpuDiagnosticProvenance.VendorCompiler, statistic.Metric.Provenance);
            var value = Assert.IsType<GpuDiagnosticValue>(statistic.Metric.Value);
            Assert.Equal(GpuDiagnosticValueType.UInt64, value.Type);
            Assert.Equal(9007199254740993ul, value.UInt64);
            var bounded = pipeline.ReadCompilerReport(new(1, 4, 4, 256, 16384, 4), _ => { }, default);
            Assert.False(bounded.Complete);
            Assert.Equal(GpuDiagnosticStatus.Invalid, bounded.Report.Status);
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.LimitExceeded), bounded.Report.Reason);
            Assert.Empty(bounded.Report.Executables);
            var boundedIdentity = Assert.IsType<GpuPipelineConstructionIdentity>(bounded.Report.Identity);
            Assert.Equal(witness.PipelineSha256, boundedIdentity.PipelineSha256);
            Assert.Equal(witness.DiagnosticConfigurationSha256, boundedIdentity.DiagnosticConfigurationSha256);
        }
        else
        {
            Assert.Equal(GpuDiagnosticStatus.Unsupported, report.Status);
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.DeviceUnsupported), report.Reason);
            Assert.Empty(report.Executables);
            var bounded = pipeline.ReadCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, _ => { }, default);
            Assert.True(bounded.Complete);
            Assert.False(bounded.Counts.EnumerationRequired);
            Assert.True(bounded.Counts.CountsComplete);
            Assert.Null(bounded.Counts.ExecutableCount);
            Assert.Null(bounded.Counts.TotalStatistics);
            Assert.Empty(bounded.Failures);
        }
        AssertValidated(device);
    }

    static unsafe void VerifyNativeWitness(CppGpuDevice device, CppGpuPipeline pipeline,
        GpuPipelineConstructionIdentity witness)
    {
        var request = new khaoz_gpu_diagnostic_read_desc
        {
            size = (uint)sizeof(khaoz_gpu_diagnostic_read_desc),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
            kind = (uint)khaoz_gpu_diagnostic_read_kind.KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY,
            max_executables = 1,
            max_text_utf8_bytes = 256,
            max_compiler_flags_utf8_bytes = 16384,
            max_enumeration_attempts = 1,
        };
        var result = new khaoz_gpu_diagnostic_read_result
        {
            size = (uint)sizeof(khaoz_gpu_diagnostic_read_result),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        Assert.Equal(0, KhaozNative.khaoz_gpu_pipeline_read_diagnostics(device.Handle, pipeline.Handle, &request, &result, null));
        Assert.Equal((uint)GpuDiagnosticAvailabilityReason.LimitExceeded, result.reason);
        Assert.Equal(0u, result.written_bytes);
        Assert.True(result.required_bytes > 0);
        var bytes = new byte[result.required_bytes];
        fixed (byte* output = bytes)
        {
            request.bytes = output;
            request.byte_capacity = (uint)bytes.Length;
            Assert.Equal(0, KhaozNative.khaoz_gpu_pipeline_read_diagnostics(device.Handle, pipeline.Handle, &request, &result, null));
        }
        Assert.Equal((uint)GpuDiagnosticStatus.Available, result.status);
        Assert.Equal((uint)bytes.Length, result.written_bytes);
        var captured = Assert.IsType<GpuPipelineConstructionIdentity>(
            JsonSerializer.Deserialize<GpuPipelineConstructionIdentity>(bytes));
        Assert.Equal(witness.PipelineSha256, captured.PipelineSha256);
        Assert.Equal(witness.DiagnosticConfigurationSha256, captured.DiagnosticConfigurationSha256);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PipelineConstructionWitnessSurvivesDisposalWithoutCapture(bool compute)
    {
        using var device = Open();
        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute);
        var construction = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline);
        var witness = construction.ConstructionIdentity;
        pipeline.Dispose();

        Assert.Same(witness, construction.ConstructionIdentity);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.PipelineSha256.Status);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.ShaderArtifactSha256.Status);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.LayoutSha256.Status);
        if (compute)
        {
            var stage = Assert.Single(witness.Stages);
            Assert.Equal(("compute", "main"), (stage.Stage, stage.EntryPoint));
            Assert.Equal((1u, 1u, 1u), (witness.LocalSizeX, witness.LocalSizeY, witness.LocalSizeZ));
        }
    }

    [NativeTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PipelineWitnessReflectsEffectiveConfiguration(bool compute, bool validationArmed)
    {
        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ValidationFixture);
        var provider = new CppVulkanProvider();
        var settings = Assert.IsType<CppVulkanDiagnosticSettings>(provider.ResolveHeadlessSettings(new(false, false)));
        var validation = validationArmed ? VulkanValidationMode.On : VulkanValidationMode.Off;
        var startup = settings.Startup with { Validation = validation };
        using var device = Assert.IsType<CppGpuDevice>(provider.CreateHeadless(settings with { Startup = startup }).Device);
        Assert.Equal(validationArmed, device.ValidationState.Armed);

        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute);
        var construction = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline);
        var configuration = construction.ConstructionIdentity.DiagnosticConfigurationSha256;

        Assert.Equal(GpuDiagnosticStatus.Available, configuration.Status);
        Assert.NotNull(configuration.Sha256);
    }

    static CppGpuResource CreateDiagnosticPipeline(IGpuResourceFactory factory, bool compute)
    {
        if (compute)
        {
            using var shader = factory.CreateComputeShader(EmptyComputeProgram("diagnostic-compute"));
            return Assert.IsType<CppGpuComputePipeline>(factory.CreateComputePipeline(new(shader)));
        }

        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        return Assert.IsType<CppGpuPipeline>(factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(GpuDiagnosticStatus.Unsupported, GpuDiagnosticAvailabilityReason.NotRequested)]
    [InlineData(GpuDiagnosticStatus.Invalid, GpuDiagnosticAvailabilityReason.QueryFailed)]
    public void PipelineCompilerReportPreservesNativeAvailability(GpuDiagnosticStatus status, GpuDiagnosticAvailabilityReason reason)
    {
        var witness = KhaozEngine.Gpu.Vulkan.Internal.VulkanPipelineDiagnostics.DisabledIdentity;
        var native = new khaoz_gpu_diagnostic_read_result { status = (uint)status, reason = (uint)reason };
        var report = CppGpuDiagnosticPipeline.MaterializeCompilerReport(witness, in native, []);
        Assert.Same(witness, report.Identity);
        Assert.Equal(status, report.Status);
        Assert.Empty(report.Executables);
    }

    [Fact, Trait("Category", "Native")]
    public void TimestampLossRefusalUsesTheTimestampFamily()
    {
        var native = new khaoz_gpu_refusal { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DEVICE_LOST };
        var refusal = Assert.IsType<GpuTimestampStateException>(NativeGpuTimestampRefusal.Translate(in native,
            GpuBackendKind.VulkanNative, nameof(IGpuTimestampPool.TryResolve), "Device unavailable", "completion"));
        Assert.Equal(GpuTimestampRefusal.TimestampDeviceUnavailable, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
    }

    [NativeFact]
    public void ForeignCandidateTimestampPoolIdentifiesItsOwnerAndType()
    {
        using var device = Assert.IsType<CppGpuDevice>(Open());
        using var other = Assert.IsType<CppGpuDevice>(Open());
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        using var foreign = Assert.IsType<CppGpuTimestampPool>(other.Factory.CreateTimestampPool(1));
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => commands.BeginTimestamps(foreign, 1));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, refusal.Reason);
        Assert.Equal("pool", refusal.ParamName);
        Assert.Equal(typeof(CppGpuTimestampPool), refusal.ActualType);
        Assert.Equal(typeof(CppGpuTimestampPool), refusal.ExpectedType);
        Assert.Equal(foreign.Handle, refusal.ResourceHandle);
        Assert.Equal(device.Handle, refusal.ExpectedOwner);
        Assert.Equal(other.Handle, refusal.ActualOwner);
        commands.End();
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenDiagnosticRefusalIdentifiesRuntimeInvocations(bool compilerMetadata)
    {
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        var request = new GpuPipelineDiagnosticRequest(compilerMetadata, true);
        var baseline = provider.ResolveHeadlessSettings(new(false, false));
        var fromResolve = Assert.Throws<VulkanFeatureException>(() => provider.ResolveHeadlessSettings(request));
        var frozen = baseline.WithDiagnostics(request);
        VulkanFeatureException fromOpen;
        using (VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal))
            fromOpen = Assert.Throws<VulkanFeatureException>(() => provider.CreateHeadless(frozen));
        const string feature = nameof(GpuPipelineDiagnosticRequest.RuntimeInvocations);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, fromResolve.Reason);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, fromOpen.Reason);
        Assert.Equal(feature, fromResolve.FeatureName);
        Assert.Equal(feature, fromOpen.FeatureName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, fromResolve.DiagnosticReason);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, fromOpen.DiagnosticReason);
        Assert.Equal(request, fromResolve.DiagnosticRequest);
        Assert.Equal(request, fromOpen.DiagnosticRequest);
    }
}
