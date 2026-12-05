using System;
using System.IO;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class D3D11PreciseShaderWorkerTests
{
    const uint IeeeStrictness = 0x00002000;
    static GpuShaderBundle Fixtures => GpuShaderBundle.FromAssembly(typeof(D3D11PreciseShaderWorkerTests).Assembly);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Workers_partition_precise_programs_and_preserve_options_on_cache_hits(bool compute, bool cached)
    {
        string directory = Path.Combine(Path.GetTempPath(), "ke-precise-workers-" + Guid.NewGuid().ToString("N"));
        var cache = new D3D11DxbcCache(directory);
        using var release = new ManualResetEventSlim();
        var build = new BuildApi(release);
        var compiler = Compiler(build, cache);
        try
        {
            // Give both active flights the same program key and HLSL to isolate FXC policy.
            if (compute)
            {
                var ordinaryProgram = Fixtures.GetCompute("landing12Compute.scalar-default");
                var preciseFixture = Fixtures.GetCompute("landing12Compute.scalar-precise");
                var preciseProgram = new GpuComputeProgram(ordinaryProgram.Id, ordinaryProgram.Variant,
                    ordinaryProgram.Compute, ordinaryProgram.Bindings, ordinaryProgram.ThreadGroupSizeX,
                    ordinaryProgram.ThreadGroupSizeY, ordinaryProgram.ThreadGroupSizeZ, preciseFixture.PreciseMath);
                var keys = (
                    Key(D3D11ShaderStage.Compute, ordinaryProgram.Compute, 0),
                    Key(D3D11ShaderStage.Compute, preciseProgram.Compute, IeeeStrictness));
                SeedCache(cache, keys, cached);

                using var ordinary = (D3D11ComputeShader)compiler.CreateComputeShader(ordinaryProgram);
                using var precise = (D3D11ComputeShader)compiler.CreateComputeShader(preciseProgram);
                release.Set();
                Assert.Equal(new byte[] { 0 }, ordinary.Bytecode.ToArray());
                Assert.Equal(new byte[] { 1 }, precise.Bytecode.ToArray());
                Assert.Contains("Flags1=0x00002000", precise.DiagnosticEvidence!.Flags);
                Assert.Same(ordinaryProgram, ordinary.Program);
                Assert.Same(preciseProgram, precise.Program);
                AssertCache(cache, keys);
            }
            else
            {
                var ordinaryProgram = Fixtures.Get("landing12Compute.vertex-default");
                var preciseFixture = Fixtures.Get("landing12Compute.vertex-precise");
                var preciseProgram = new GpuShaderProgram(ordinaryProgram.Id, ordinaryProgram.Variant,
                    preciseFixture.VertexPreciseMath, ordinaryProgram.Vertex, ordinaryProgram.Fragment, ordinaryProgram.Bindings);
                var keys = (
                    Key(D3D11ShaderStage.Vertex, ordinaryProgram.Vertex, 0),
                    Key(D3D11ShaderStage.Vertex, preciseProgram.Vertex, IeeeStrictness));
                SeedCache(cache, keys, cached);

                using var ordinary = compiler.CreateShaderSet(ordinaryProgram);
                using var precise = compiler.CreateShaderSet(preciseProgram);
                release.Set();
                Assert.Equal(new byte[] { 0 }, ordinary.VertexShaderBytecode.ToArray());
                Assert.Equal(new byte[] { 1 }, precise.VertexShaderBytecode.ToArray());
                Assert.Contains("Flags1=0x00002000", ((D3D11ShaderSet)precise).VertexEvidence!.Flags);
                Assert.Contains("Flags1=0x00000000", ((D3D11ShaderSet)precise).PixelEvidence!.Flags);
                Assert.Same(ordinaryProgram, ((D3D11ShaderSet)ordinary).Program);
                Assert.Same(preciseProgram, ((D3D11ShaderSet)precise).Program);
                AssertCache(cache, keys);
            }
        }
        finally
        {
            release.Set();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_precise_flights_retry_with_the_same_policy(bool compute)
    {
        string directory = Path.Combine(Path.GetTempPath(), "ke-precise-retry-" + Guid.NewGuid().ToString("N"));
        var cache = new D3D11DxbcCache(directory);
        using var release = new ManualResetEventSlim(true);
        var failure = new ShaderValidationException("synthetic compile failure");
        var build = new BuildApi(release) { Failure = failure };
        var compiler = Compiler(build, cache);
        try
        {
            if (compute)
            {
                var program = Fixtures.GetCompute("landing12Compute.scalar-precise");
                using var failed = (D3D11ComputeShader)compiler.CreateComputeShader(program);
                Assert.Same(failure, Assert.Throws<ShaderValidationException>(() => failed.Bytecode));
                using var retry = (D3D11ComputeShader)compiler.CreateComputeShader(program);
                Assert.Equal(new byte[] { 1 }, retry.Bytecode.ToArray());
            }
            else
            {
                var program = Fixtures.Get("landing12Compute.vertex-precise");
                using var failed = compiler.CreateShaderSet(program);
                Assert.Same(failure, Assert.Throws<ShaderValidationException>(() => failed.VertexShaderBytecode));
                using var retry = compiler.CreateShaderSet(program);
                Assert.Equal(new byte[] { 1 }, retry.VertexShaderBytecode.ToArray());
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    static D3D11ShaderCompiler Compiler(BuildApi build, D3D11DxbcCache cache) =>
        new(new DeviceLiveness(), new DeviceApi(build), cache, 0,
            new(false, D3D11RecordMode.Deferred, false, false), null!);

    static string Key(D3D11ShaderStage stage, GpuShaderStageCode code, uint flags) =>
        D3D11ShaderKey.ForBundle(stage, flags, default, code.EntryPoint, code.Hlsl);

    static void SeedCache(D3D11DxbcCache cache, (string Ordinary, string Precise) keys, bool cached)
    {
        if (!cached) return;
        Assert.True(cache.TryWrite(keys.Ordinary, [0]));
        Assert.True(cache.TryWrite(keys.Precise, [1]));
    }

    static void AssertCache(D3D11DxbcCache cache, (string Ordinary, string Precise) keys)
    {
        Assert.Equal(new byte[] { 0 }, cache.TryRead(keys.Ordinary));
        Assert.Equal(new byte[] { 1 }, cache.TryRead(keys.Precise));
    }

    sealed class DeviceApi(BuildApi build) : ID3D11ShaderCompilerApi
    {
        public ID3D11ShaderBuildApi Compilation => build;
        public D3D11CompiledPair Pair(string vertex, string pixel, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public D3D11CompiledCompute Compute(string source, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public object CreateShader(byte[] dxbc, D3D11ShaderStage stage) => throw new InvalidOperationException();
    }

    sealed class BuildApi(ManualResetEventSlim release) : ID3D11ShaderBuildApi
    {
        internal ShaderValidationException? Failure;
        public D3D11CompiledPair Pair(string vertex, string pixel, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public D3D11CompiledCompute Compute(string source, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public D3D11CompiledPair Pair(string vertex, string pixel, uint flags, D3D11DxbcCache? cache, GpuShaderCompileOptions options)
            => throw new InvalidOperationException();
        public D3D11CompiledCompute Compute(string source, uint flags, D3D11DxbcCache? cache, GpuShaderCompileOptions options)
            => throw new InvalidOperationException();

        public D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? cache)
            => new(Compile(D3D11ShaderStage.Vertex, program.Vertex,
                D3D11ShaderCompileFlags.For(D3D11ShaderStage.Vertex, flags, new(program.VertexPreciseMath)), cache!), [2]);

        public D3D11CompiledCompute Compute(GpuComputeProgram program, uint flags, D3D11DxbcCache? cache)
            => new(Compile(D3D11ShaderStage.Compute, program.Compute, flags, cache!),
                program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);

        byte[] Compile(D3D11ShaderStage stage, GpuShaderStageCode code, uint flags, D3D11DxbcCache cache)
        {
            release.Wait();
            if (Interlocked.Exchange(ref Failure, null) is { } failure) throw failure;
            string key = Key(stage, code, flags);
            byte[]? bytes = cache.TryRead(key);
            if (bytes is not null) return bytes;
            bytes = [(flags & IeeeStrictness) != 0 ? (byte)1 : (byte)0];
            Assert.True(cache.TryWrite(key, bytes));
            return bytes;
        }
    }
}
