using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public sealed partial class RendererPerfConstructionTests
{
    [Fact]
    public void The_compute_capture_round_trips_and_replays_the_exact_bundle_variant()
    {
        var source = ComputeBundle();
        var wide = source.GetCompute("step", "wide");
        var captured = CaptureCompute(wide);
        byte[] json = RendererPerfCompilerJson.Serialize(captured, 1048576);
        var inventory = RendererPerfCompilerJson.Parse(json, 1048576);
        Assert.Equal(json, RendererPerfCompilerJson.Serialize(inventory, 1048576));
        var shader = Assert.Single(inventory.Shaders);
        Assert.Equal(new RendererPerfBundleProgramReference("step", "wide", GpuBackendKind.VulkanNative), shader.BundleProgram);
        var stage = Assert.Single(shader.Stages);
        Assert.Equal(("compute", "main", 8u, 4u, 2u), (stage.Stage, stage.EntryPoint, stage.LocalX, stage.LocalY, stage.LocalZ));
        Assert.Equal(wide.Compute.Spirv.ToArray(), Convert.FromBase64String(stage.Source));

        using var diagnostic = ComputeDiagnostic();
        var cold = CollectReplay(inventory, diagnostic, source);

        Assert.Empty(cold.Failures);
        Assert.Equal(RendererPerfCollectionState.Complete, cold.Compiler.State);
        Assert.Same(wide, diagnostic.LastBundledComputeProgram);
        var witness = Assert.Single(cold.Pipelines).Identity;
        Assert.Equal((8u, 4u, 2u), (witness.LocalSizeX, witness.LocalSizeY, witness.LocalSizeZ));
    }

    [Fact]
    public void Compute_inventory_round_trips_with_unavailable_configuration_and_refuses_correspondence()
    {
        const int maximumBytes = 1048576;
        const int maximumOperations = 9;
        var source = ComputeBundle();
        var captured = CaptureCompute(source.GetCompute("step", "wide"));
        using var diagnostic = ComputeDiagnostic();
        var replay = CollectReplay(captured, diagnostic, source);
        Assert.Empty(replay.Failures);
        Assert.Empty(RendererPerfCompilerCorrespondence.Validate(captured, replay.Pipelines, replay.Compiler,
            maximumOperations, captured.Operations[0]));

        var occurrence = Assert.Single(captured.Occurrences);
        var unavailable = new GpuDiagnosticDigest(null, GpuDiagnosticIdentityEncoding.ConfigurationDomain,
            GpuDiagnosticStatus.Unsupported, "The candidate does not expose its effective configuration.");
        var witness = occurrence.Production with { DiagnosticConfigurationSha256 = unavailable };
        var inventory = captured with { Occurrences = [occurrence with { Production = witness }] };

        Assert.Multiple(
            () =>
            {
                byte[] json = RendererPerfCompilerJson.Serialize(inventory, maximumBytes);
                var detached = RendererPerfCompilerJson.Parse(json, maximumBytes);
                Assert.Equal(unavailable, Assert.Single(detached.Occurrences).Production.DiagnosticConfigurationSha256);
                Assert.Equal(json, RendererPerfCompilerJson.Serialize(detached, maximumBytes));
            },
            () => Assert.Contains("device configuration",
                Assert.Single(RendererPerfCompilerCorrespondence.Validate(inventory, replay.Pipelines, replay.Compiler,
                    maximumOperations, inventory.Operations[0])), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Byte_identical_compute_variants_have_distinct_construction_identities()
    {
        var source = ComputeBundle();
        var inventory = CaptureCompute(source.GetCompute("step"), source.GetCompute("step", "wide"));

        Assert.Equal(2, inventory.Shaders.Length);
        Assert.Equal(2, inventory.Recipes.Length);
        Assert.NotEqual(inventory.Recipes[0].RecipeSha256, inventory.Recipes[1].RecipeSha256);
    }

    [Theory]
    [InlineData("payload", RendererPerfReplayRefusal.BundleComputeStageMismatch)]
    [InlineData("invalid-base64", RendererPerfReplayRefusal.BundleComputeStageMismatch)]
    [InlineData("entry", RendererPerfReplayRefusal.BundleComputeStageMismatch)]
    [InlineData("x", RendererPerfReplayRefusal.BundleComputeWorkgroupMismatch)]
    [InlineData("y", RendererPerfReplayRefusal.BundleComputeWorkgroupMismatch)]
    [InlineData("z", RendererPerfReplayRefusal.BundleComputeWorkgroupMismatch)]
    [InlineData("backend", RendererPerfReplayRefusal.BundleBackendMismatch)]
    [InlineData("source", RendererPerfReplayRefusal.BundleProgramSourceMissing)]
    public void Cold_replay_refuses_a_bundled_compute_mismatch_before_creating_a_shader(string fault, RendererPerfReplayRefusal reason)
    {
        var source = ComputeBundle();
        var inventory = CaptureCompute(source.GetCompute("step", "wide"));
        var shader = Assert.Single(inventory.Shaders);
        var stage = Assert.Single(shader.Stages);
        stage = fault switch
        {
            "payload" => stage with { Source = Convert.ToBase64String([1, 2, 3, 4]) },
            "invalid-base64" => stage with { Source = "!" },
            "entry" => stage with { EntryPoint = "other" },
            "x" => stage with { LocalX = 1 },
            "y" => stage with { LocalY = 1 },
            "z" => stage with { LocalZ = 1 },
            _ => stage,
        };
        shader = shader with { Stages = [stage] };
        if (fault == "backend")
            shader = shader with { BundleProgram = shader.BundleProgram! with { Backend = GpuBackendKind.MetalNative } };
        using var diagnostic = ComputeDiagnostic();
        diagnostic.FactoryFailure = new InvalidOperationException("Replay entered the factory before checking the recipe.");
        var cold = CollectReplay(inventory with { Shaders = [shader] }, diagnostic, fault == "source" ? null : source);

        var failure = Assert.IsType<RendererPerfReplayException>(Assert.Single(cold.Failures).Error);
        Assert.Equal((reason, "step", "wide", GpuBackendKind.VulkanNative),
            (failure.Reason, failure.ProgramId, failure.Variant, failure.Backend));
        Assert.Equal(shader.BundleProgram!.Backend, failure.CapturedBackend);
        Assert.Empty(cold.Pipelines);
    }

    [Theory]
    [InlineData(GpuBackendKind.MetalNative, false)]
    [InlineData(GpuBackendKind.MetalNative, true)]
    [InlineData(GpuBackendKind.Direct3D11Native, false)]
    [InlineData(GpuBackendKind.Direct3D11Native, true)]
    public void Replay_requires_the_exact_bundled_text_for_its_backend(GpuBackendKind backend, bool changed)
    {
        var source = ComputeBundle();
        var program = source.GetCompute("step", "wide");
        var inventory = CaptureCompute(backend, program);
        var shader = Assert.Single(inventory.Shaders);
        var stage = Assert.Single(shader.Stages);
        var recipe = Assert.Single(inventory.Recipes);
        bool metal = backend == GpuBackendKind.MetalNative;
        Assert.Equal(metal ? program.Compute.Msl : program.Compute.Hlsl, stage.Source);
        if (changed)
        {
            var altered = stage with { Source = metal ? program.Compute.Hlsl : program.Compute.Msl };
            inventory = inventory with { Shaders = [shader with { Stages = [altered] }] };
        }

        using var diagnostic = new RendererPerfConstructionFixture { ActualBackend = backend };
        var owned = new List<(string Kind, IDisposable Resource)>();
        var budget = new RendererPerfUnitBudget(new(() => 0, 1000), 0, 1000, default);
        try
        {
            object Replay() => RendererPerfReplayGraph.Create(inventory, recipe, diagnostic.Factory, backend, source, owned, budget);
            if (!changed)
            {
                Assert.IsAssignableFrom<IGpuComputePipeline>(Replay());
                Assert.Same(program, diagnostic.LastBundledComputeProgram);
                return;
            }
            var failure = Assert.Throws<RendererPerfReplayException>(() => Replay());
            Assert.Equal((RendererPerfReplayRefusal.BundleComputeStageMismatch, program.Id, program.Variant, backend),
                (failure.Reason, failure.ProgramId, failure.Variant, failure.Backend));
            Assert.Empty(owned);
        }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--)
                owned[i].Resource.Dispose();
        }
    }

    [Fact]
    public void Open_list_tracking_enforces_the_compiled_compute_binding_table()
    {
        using var device = new OpenListTrackingGpuDevice();
        var program = ComputeBundle().GetCompute("step", "wide");
        var factory = new PostTraceFactory(device.Factory, null);
        using var shader = factory.CreateComputeShader(program);
        using var acceptedLayout = factory.CreateResourceLayout(ComputeLayout(GpuResourceKind.UniformBuffer));
        using var refusedLayout = factory.CreateResourceLayout(ComputeLayout(GpuResourceKind.Sampler));
        using var pipeline = factory.CreateComputePipeline(new(shader, acceptedLayout));

        Assert.Equal((8u, 4u, 2u), (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
        var failure = Assert.Throws<ShaderValidationException>(() => factory.CreateComputePipeline(new(shader, refusedLayout)));
        Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, failure.Reason);
        Assert.Equal("step", failure.Label);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.Equal(0, failure.Set);
        Assert.Equal(0, failure.Binding);
    }

    static GpuResourceLayoutDescription ComputeLayout(GpuResourceKind kind) => new(new GpuResourceLayoutElement("Params", kind, GpuShaderStages.Compute));

    static RendererPerfCompilerInventory CaptureCompute(params GpuComputeProgram[] programs)
        => CaptureCompute(GpuBackendKind.VulkanNative, programs);

    static RendererPerfCompilerInventory CaptureCompute(GpuBackendKind backend, params GpuComputeProgram[] programs)
    {
        using var production = new RendererPerfConstructionFixture { ActualBackend = backend };
        var capture = new RendererPerfConstructionCapture(OneOperation());
        capture.BeginOperation(0);
        var factory = RendererPerfDevice.Wrap(production, Recorder(), capture).Factory;
        using var layout = factory.CreateResourceLayout(ComputeLayout(GpuResourceKind.UniformBuffer));
        foreach (var program in programs)
        {
            using var shader = factory.CreateComputeShader(program);
            Assert.Same(program, production.LastBundledComputeProgram);
            using var pipeline = factory.CreateComputePipeline(new(shader, layout));
        }
        capture.EndOperation();
        var inventory = capture.Freeze();
        Assert.True(inventory.Complete, inventory.Reason);
        return inventory;
    }

    static RendererPerfConstructionFixture ComputeDiagnostic() => new()
    {
        Configuration = RendererPerfConstructionFixture.Diagnostic,
        CompilerApi = new RendererPerfCompilerPublicationFixture.ScalarsApi(),
    };

    static RendererPerfColdResult CollectReplay(RendererPerfCompilerInventory inventory, RendererPerfConstructionFixture diagnostic,
        IGpuShaderProgramSource? source)
    {
        using var context = new GpuDeviceContext(diagnostic, null, null,
            new(GpuBackendKind.VulkanNative, GpuBackendSource.UserPreference, null), true);
        return RendererPerfColdCollector.Collect(inventory, RendererPerfSchedules.For("pilot"), context,
            RendererPerfConstructionFixture.Production, new(new(() => 0, 1000), 0, 1000, default),
            backend => RendererPerfCompilerReadContract.ForAvailable(backend, 1048576), (_, _) => { }, source);
    }

    internal static GpuShaderBundle ComputeBundle()
    {
        uint[] words =
        [
            0x07230203, 0x00010300, 0, 5, 0,
            0x00020011, 1,
            0x0003000e, 0, 1,
            0x0005000f, 5, 1, 0x6e69616d, 0,
            0x00060010, 1, 17, 8, 4, 2,
            0x00020013, 2, 0x00030021, 3, 2,
            0x00050036, 2, 1, 0, 3, 0x000200f8, 4, 0x000100fd, 0x00010038,
        ];
        byte[] bytes = new byte[words.Length * sizeof(uint)];
        for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * sizeof(uint)), words[i]);
        string spirv = Convert.ToBase64String(bytes);
        string Entry(string variant) => $$"""
            {
              "id": "step", "variant": "{{variant}}", "kind": "compute", "computePreciseMath": false, "workgroupSize": [8, 4, 2],
              "bindings": [{ "name": "Params", "set": 0, "binding": 0, "kind": "UniformBuffer", "metal": 0, "hlsl": 0 }],
              "compute": { "entryPoint": "stepMain", "spirv": "{{spirv}}", "msl": "kernel void stepMain() {}",
                "hlsl": "[numthreads(8,4,2)] void stepMain() {}" }
            }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes($$"""
            {"format":"khaoz-shader-bundle","version":3,"slangc":"2026.23","programs":[{{Entry("")}},{{Entry("wide")}}]}
            """));
        return GpuShaderBundle.Load(stream, "renderer-perf compute fixture");
    }
}
