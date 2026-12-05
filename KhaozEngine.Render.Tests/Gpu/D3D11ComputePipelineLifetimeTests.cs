using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class D3D11ComputePipelineLifetimeTests
{
    [Fact]
    public void Bundled_compute_keeps_its_entry_size_and_payload_identity_through_preparation()
    {
        const string hlsl = "[numthreads(8, 4, 2)] void computeMain() {}";
        byte[] dxbc = [0x44, 0x58, 0x42, 0x43, 5];
        var program = new GpuComputeProgram("scratch", "wide",
            new("computeMain", ReadOnlyMemory<byte>.Empty, "", hlsl), [], 8, 4, 2);
        var native = new BundledComputeCompilerApi(dxbc);
        using var shader = (D3D11ComputeShader)native.CreateCompiler().CreateComputeShader(program);
        GpuPipelineConstructionIdentity identity;

        using (var pipeline = new D3D11ComputePipeline(new GpuComputePipelineDescription(shader)))
        {
            Assert.Equal((8u, 4u, 2u), (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
            Assert.Equal(dxbc, shader.Bytecode.ToArray());
            identity = pipeline.ConstructionIdentity;
            shader.EnsureCompilationReady();
            Assert.Null(native.Handle);
            ((IGpuComputeShader)shader).EnsureDeviceReady();
            Assert.NotNull(native.Handle);
            Assert.Same(native.Handle, ((ID3D11ComputePipelineState)pipeline).ComputeShader);
        }

        var stage = Assert.Single(identity.Stages);
        Assert.Equal("compute", stage.Stage);
        Assert.Equal("computeMain", stage.EntryPoint);
        Assert.Equal((8u, 4u, 2u), (identity.LocalSizeX, identity.LocalSizeY, identity.LocalSizeZ));
        Assert.Equal("khaozengine.bundle-hlsl/1", stage.SourceSha256.Source);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hlsl))), stage.SourceSha256.Sha256);
        Assert.Equal("dxbc.bytes/1", stage.ShaderArtifactSha256.Source);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(dxbc)), stage.ShaderArtifactSha256.Sha256);
        var options = shader.DiagnosticEvidence!.CodeGenerationOptions.ToDictionary(option => option.Key, option => option.Value);
        Assert.Equal("cs_5_0", options["d3d.profile"]);
        Assert.Equal(D3D11ShaderDebug.Optimized, uint.Parse(options["d3d.flags1"], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        Assert.Contains("program=scratch,variant=wide", identity.CompilerFlags);
        Assert.False(native.Handle!.IsDisposed);
        shader.Dispose();
        Assert.True(native.Handle.IsDisposed);
    }

    [Theory]
    [InlineData(16u, 4u, 2u)]
    [InlineData(8u, 8u, 2u)]
    [InlineData(8u, 4u, 4u)]
    public void Overlapping_bundled_compute_requests_keep_their_own_workgroup_dimensions(uint x, uint y, uint z)
    {
        var first = LoadCompute("step", "wide", 8, 4, 2);
        var second = LoadCompute("step", "wide", x, y, z);

        WithOverlappingCompiles(first, second, null, (firstShader, secondShader) =>
        {
            RequireSizes(firstShader, (8, 4, 2));
            RequireSizes(secondShader, (x, y, z));
        });
    }

    [Theory]
    [InlineData("alternate", "wide")]
    [InlineData("step", "narrow")]
    public void Overlapping_bundled_compute_failures_name_their_own_program_and_variant(string id, string variant)
    {
        var first = LoadCompute("step", "wide", 8, 4, 2);
        var second = LoadCompute(id, variant, 8, 4, 2);
        WithOverlappingCompiles(first, second, program =>
        {
            throw new ShaderValidationException(ShaderValidationRefusal.D3D11FxcRejected, "Compiler rejected the test shader.")
            {
                Label = $"{program.Id}/{program.Variant} [compute]",
                Profile = "cs_5_0",
                Stage = GpuShaderStages.Compute,
            };
        }, (firstShader, secondShader) =>
        {
            RequireCompilerRefusal(firstShader, "step/wide [compute]");
            RequireCompilerRefusal(secondShader, $"{id}/{variant} [compute]");
        });
    }

    [Fact]
    public void Overlapping_bundled_compute_requests_use_policy_specific_bytecode_and_evidence()
    {
        var ordinary = LoadCompute("step", "wide", 8, 4, 2);
        GpuComputeProgram precise = new(ordinary.Id, ordinary.Variant, ordinary.Compute, ordinary.Bindings,
            ordinary.ThreadGroupSizeX, ordinary.ThreadGroupSizeY, ordinary.ThreadGroupSizeZ, preciseMath: true);
        const uint strict = 0x00002000;
        WithOverlappingCompiles(ordinary, precise, null, (first, second) =>
        {
            var defaultShader = Assert.IsType<D3D11ComputeShader>(first);
            var preciseShader = Assert.IsType<D3D11ComputeShader>(second);
            Assert.Equal(D3D11ShaderDebug.Optimized, CapturedFlags(defaultShader));
            Assert.Equal(D3D11ShaderDebug.Optimized | strict, CapturedFlags(preciseShader));
            var options = preciseShader.DiagnosticEvidence!.CodeGenerationOptions;
            Assert.Contains(options, option => option.Key == "d3d.flags1" &&
                option.Value == (D3D11ShaderDebug.Optimized | strict).ToString("X8", CultureInfo.InvariantCulture));
        }, captureFlags: true);
    }

    static uint CapturedFlags(D3D11ComputeShader shader) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(shader.Bytecode.Span);

    [Fact]
    public void Bundled_compute_partitions_the_native_fxc_cache_by_effective_policy()
    {
        if (KhaozEngineD3D11.IsPlatformSupported)
            RequireFxcPolicyAndCacheKeys();
    }

    [SupportedOSPlatform("windows")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RequireFxcPolicyAndCacheKeys()
    {
        GpuComputeProgram precise = ComputePreciseMathGpuTests.Program(precise: true);
        GpuComputeProgram ordinary = new(precise.Id, precise.Variant, precise.Compute, precise.Bindings,
            precise.ThreadGroupSizeX, precise.ThreadGroupSizeY, precise.ThreadGroupSizeZ);
        string directory = Path.Combine(Path.GetTempPath(), "ke-bundled-compute-" + Guid.NewGuid().ToString("N"));
        try
        {
            const uint flags = D3D11ShaderDebug.Optimized;
            var cache = new D3D11DxbcCache(directory);
            var capture = new D3D11ShaderCompileDiagnostics();
            using var scope = capture.Use();
            var defaultCode = D3D11ShaderBuild.Compute(ordinary, flags, cache);
            var preciseCode = D3D11ShaderBuild.Compute(precise, flags, cache);
            Assert.NotEmpty(defaultCode.Dxbc);
            Assert.NotEmpty(preciseCode.Dxbc);
            var records = capture.GetRecords();
            var defaultCompile = Assert.Single(records, record => record.FxcFlags == flags);
            var preciseCompile = Assert.Single(records, record => record.FxcFlags == (flags | 0x00002000u));
            Assert.Equal("cs_5_0", preciseCompile.FxcProfile);
            Assert.Equal(precise.Compute.EntryPoint, preciseCompile.EntryPoint);
            Assert.NotEqual(defaultCompile.SourceKey, preciseCompile.SourceKey);
            Assert.Equal(defaultCode.Dxbc, cache.TryRead(defaultCompile.SourceKey));
            Assert.Equal(preciseCode.Dxbc, cache.TryRead(preciseCompile.SourceKey));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    static GpuComputeProgram LoadCompute(string id, string variant, uint x, uint y, uint z)
    {
        var bundle = new JsonObject
        {
            ["format"] = "khaoz-shader-bundle",
            ["version"] = 3,
            ["slangc"] = "2026.23",
            ["programs"] = new JsonArray(GpuShaderBundleTests.ComputeRecord(id, variant, x, y: y, z: z)),
        };
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(bundle.ToJsonString()));
        return GpuShaderBundle.Load(stream, "overlapping compute").GetCompute(id, variant);
    }

    static void WithOverlappingCompiles(GpuComputeProgram firstProgram, GpuComputeProgram secondProgram,
        Action<GpuComputeProgram>? onCompile, Action<IGpuComputeShader, IGpuComputeShader> verify, bool captureFlags = false)
    {
        Assert.Equal(firstProgram.Compute.Hlsl, secondProgram.Compute.Hlsl);
        Assert.Equal(firstProgram.Compute.EntryPoint, secondProgram.Compute.EntryPoint);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new BundledComputeCompilerApi([0x44, 0x58, 0x42, 0x43, 5], program =>
        {
            if (ReferenceEquals(program, firstProgram))
            {
                entered.SetResult();
                release.Task.GetAwaiter().GetResult();
            }
            onCompile?.Invoke(program);
        }, captureFlags);
        var cache = new D3D11DxbcCache(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var compiler = native.CreateCompiler(cache);
        using var first = compiler.CreateComputeShader(firstProgram);
        IGpuComputeShader second;
        try
        {
            entered.Task.GetAwaiter().GetResult();
            second = compiler.CreateComputeShader(secondProgram);
        }
        finally
        {
            release.SetResult();
        }
        using (second)
            verify(first, second);
    }

    static void RequireSizes(IGpuComputeShader shader, (uint X, uint Y, uint Z) expected)
    {
        Assert.Equal(expected, (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
        using var pipeline = new D3D11ComputePipeline(new GpuComputePipelineDescription(shader));
        var identity = pipeline.ConstructionIdentity;
        Assert.Equal(expected, (identity.LocalSizeX, identity.LocalSizeY, identity.LocalSizeZ));
    }

    static void RequireCompilerRefusal(IGpuComputeShader shader, string label)
    {
        var refusal = Assert.Throws<ShaderValidationException>(shader.EnsureCompilationReady);
        Assert.Equal(ShaderValidationRefusal.D3D11FxcRejected, refusal.Reason);
        Assert.Equal(label, refusal.Label);
        Assert.Equal(GpuShaderStages.Compute, refusal.Stage);
        Assert.Equal("cs_5_0", refusal.Profile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PipelineDisposalDuringCompileJoin_RefusesBeforeNativeShaderCreation(bool explicitLiveness)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var scheduler = new HeldJoinScheduler(entered, release);
        byte[] bytes = [0x44, 0x58, 0x42, 0x43, 1];
        var preparation = D3D11ShaderCompilation<D3D11PreparedCompute>.Start(
            () => new(new(bytes, 8, 4, 2), null), scheduler: scheduler);
        var liveness = new DeviceLiveness();
        var handle = new NativeHandle();
        int creates = 0;
        using var shader = new D3D11ComputeShader(liveness, preparation, _ =>
        {
            Interlocked.Increment(ref creates);
            return handle;
        });
        var description = new GpuComputePipelineDescription(shader);
        using var pipeline = explicitLiveness
            ? new D3D11ComputePipeline(liveness, description)
            : new D3D11ComputePipeline(description);
        var bind = Task.Run(() => Record.Exception(() =>
        {
            _ = ((ID3D11ComputePipelineState)pipeline).ComputeShader;
        }));
        try
        {
            entered.Wait();
            Assert.False(bind.IsCompleted);
            pipeline.Dispose();
            Assert.True(pipeline.IsDisposed);
            Assert.False(shader.IsDisposed);
            Assert.True(liveness.IsAlive);
        }
        finally { release.Set(); }

        Assert.IsType<ObjectDisposedException>(await bind);
        Assert.Equal(0, creates);
        Assert.Equal(bytes, shader.Bytecode.ToArray());
        Assert.Same(handle, shader.ShaderHandle);
        Assert.Equal(1, creates);
        pipeline.Dispose();
        Assert.Equal(0, handle.Disposals);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BoundPipeline_ShaderDisposalOrDeviceDeathRefusesAnotherBind(bool explicitLiveness, bool deviceDeath)
    {
        var liveness = new DeviceLiveness();
        var handle = new NativeHandle();
        using var shader = new D3D11ComputeShader(liveness, handle, [1], 8, 4, 2);
        var description = new GpuComputePipelineDescription(shader);
        using var pipeline = explicitLiveness
            ? new D3D11ComputePipeline(liveness, description)
            : new D3D11ComputePipeline(description);
        var state = (ID3D11ComputePipelineState)pipeline;
        Assert.Same(handle, state.ComputeShader);

        if (deviceDeath) liveness.MarkDead();
        else shader.Dispose();

        Assert.Throws<ObjectDisposedException>(() => state.ComputeShader);
    }

    // The compilation scheduler seam holds the consumer inside its first join, before executing the compile.
    sealed class HeldJoinScheduler(ManualResetEventSlim entered, ManualResetEventSlim release) : TaskScheduler
    {
        protected override IEnumerable<Task> GetScheduledTasks() => [];
        protected override void QueueTask(Task task) { }
        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
        {
            entered.Set();
            release.Wait();
            return TryExecuteTask(task);
        }
    }

    internal sealed class NativeHandle : IDisposable
    {
        internal bool IsDisposed => Disposals != 0;
        internal int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }

    internal sealed class BundledComputeCompilerApi(byte[] dxbc, Action<GpuComputeProgram>? onCompile = null,
        bool captureFlags = false) : ID3D11ShaderCompilerApi
    {
        internal D3D11ShaderCompiler CreateCompiler(D3D11DxbcCache? cache = null) => new(new DeviceLiveness(), this, cache, D3D11ShaderDebug.Optimized,
            new(false, D3D11RecordMode.Deferred, false, false), null!);

        internal NativeHandle? Handle { get; private set; }

        public D3D11CompiledPair Pair(string vertex, string pixel, uint flags, D3D11DxbcCache? cache) => throw new NotSupportedException();
        public D3D11CompiledCompute Compute(string source, uint flags, D3D11DxbcCache? cache) => throw new NotSupportedException();
        public D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? cache) => throw new NotSupportedException();

        public D3D11CompiledCompute Compute(GpuComputeProgram program, uint flags, D3D11DxbcCache? cache)
        {
            onCompile?.Invoke(program);
            byte[] bytes = dxbc;
            if (captureFlags)
            {
                bytes = new byte[sizeof(uint)];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes, flags);
            }
            return new(bytes, program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
        }

        public object CreateShader(byte[] code, D3D11ShaderStage stage)
        {
            Assert.Equal(dxbc, code);
            Assert.Equal(D3D11ShaderStage.Compute, stage);
            return Handle = new();
        }
    }
}
