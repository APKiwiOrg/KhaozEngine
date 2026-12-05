using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed partial class PreciseShaderCompileTests
{
    [Fact]
    public void Landing12ComputeFixturesHaveTheExpectedProgramKeys()
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(PreciseShaderCompileTests).Assembly);
        Assert.Equal(new (string, string)[]
        {
            ("landing12Compute.fft-stage", ""),
            ("landing12Compute.image-write", ""),
            ("landing12Compute.reduce", ""),
            ("landing12Compute.scalar-default", ""),
            ("landing12Compute.scalar-default", "unqualified"),
            ("landing12Compute.scalar-precise", ""),
            ("landing12Compute.timestamp", ""),
            ("landing12Compute.vertex-recolour", ""),
        }, bundle.ComputePrograms.Where(p => p.Id.StartsWith("landing12Compute.", StringComparison.Ordinal))
            .OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Variant, StringComparer.Ordinal)
            .Select(p => (p.Id, p.Variant)));
        Assert.Equal(new (string, string)[]
        {
            ("landing12Compute.image-sample", ""),
            ("landing12Compute.uniform-alias", ""),
            ("landing12Compute.vertex-default", ""),
            ("landing12Compute.vertex-default", "unqualified"),
            ("landing12Compute.vertex-precise", ""),
            ("landing12Compute.vertex-pull", ""),
        }, bundle.Programs.Where(p => p.Id.StartsWith("landing12Compute.", StringComparison.Ordinal))
            .OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Variant, StringComparer.Ordinal)
            .Select(p => (p.Id, p.Variant)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VulkanAdmissionDoesNotAddNoContractionToUnqualifiedArithmetic(bool precise)
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(PreciseShaderCompileTests).Assembly);
        var compute = bundle.GetCompute("landing12Compute.scalar-default", "unqualified");
        var graphics = bundle.Get("landing12Compute.vertex-default", "unqualified");

        // Slang can add NoContraction at compile time, so hold the compiled code fixed to isolate Vulkan admission.
        var computeRequest = new GpuComputeProgram(compute.Id, compute.Variant, compute.Compute, compute.Bindings,
            compute.ThreadGroupSizeX, compute.ThreadGroupSizeY, compute.ThreadGroupSizeZ, preciseMath: precise);
        var graphicsRequest = new GpuShaderProgram(graphics.Id, graphics.Variant, precise,
            graphics.Vertex, graphics.Fragment, graphics.Bindings);

        var fixture = new VulkanResourceFixture(shaderFloatControls: true);
        try
        {
            using var kernel = (VulkanComputeShader)fixture.Factory.CreateComputeShader(computeRequest);
            using var pair = fixture.Factory.CreateShaders(graphicsRequest);
            byte[] computeModule = DriverModule(fixture, kernel);
            byte[] vertexModule = DriverModule(fixture, pair, "vertex");
            RequireMultiplyAndAdd(computeModule);
            RequireMultiplyAndAdd(vertexModule);
            Assert.Empty(NoContractionResults(computeModule));
            Assert.Empty(NoContractionResults(vertexModule));
            Assert.Equal(precise, SignedZeroDeclaration(computeModule).Mode);
            Assert.Equal(precise, SignedZeroDeclaration(vertexModule).Mode);
        }
        finally { fixture.Modules.DestroyAll(); }
    }

    [Fact]
    public void BundledVulkanModulesKeepTheirPrecisionAndSurviveShaderDisposal()
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(PreciseShaderCompileTests).Assembly);
        var fixture = new VulkanResourceFixture(shaderFloatControls: true);
        var defaultKeys = (Compute: "landing12Compute.scalar-default", Graphics: "landing12Compute.vertex-default");
        var preciseKeys = (Compute: "landing12Compute.scalar-precise", Graphics: "landing12Compute.vertex-precise");
        (ulong Compute, ulong Vertex, ulong Fragment) Open(bool precise, (string Compute, string Graphics) expected)
        {
            var compute = bundle.GetCompute(precise ? "landing12Compute.scalar-precise" : "landing12Compute.scalar-default");
            var graphics = bundle.Get(precise ? "landing12Compute.vertex-precise" : "landing12Compute.vertex-default");
            var requests = new List<GpuShaderRequest>();
            Action<GpuShaderRequest>? previous = GpuShaderRequestObservation.Observer;
            GpuShaderRequestObservation.Observer = requests.Add;
            (ulong Compute, ulong Vertex, ulong Fragment) modules;
            try
            {
                using var kernel = (VulkanComputeShader)fixture.Factory.CreateComputeShader(compute);
                using var pair = (VulkanShaderSet)fixture.Factory.CreateShaders(graphics);
                modules = (kernel.Module, pair.VertexModule, pair.FragmentModule);
            }
            finally { GpuShaderRequestObservation.Observer = previous; }

            var computeKeys = requests.Where(request => request.Stages.Any(stage => stage.Stage == GpuShaderStages.Compute))
                .Select(request => (request.ProgramId, request.Variant)).Distinct();
            var graphicsKeys = requests.Where(request => request.Stages.Any(stage => stage.Stage == GpuShaderStages.Vertex))
                .Select(request => (request.ProgramId, request.Variant)).Distinct();
            Assert.Equal((expected.Compute, ""), Assert.Single(computeKeys));
            Assert.Equal((expected.Graphics, ""), Assert.Single(graphicsKeys));
            return modules;
        }

        (ulong Compute, ulong Vertex, ulong Fragment) ordinary, strict;
        try
        {
            ordinary = Open(precise: false, defaultKeys);
            strict = Open(precise: true, preciseKeys);
            Assert.NotEqual(ordinary.Compute, strict.Compute);
            Assert.NotEqual(ordinary.Vertex, strict.Vertex);
            Assert.Equal(ordinary.Fragment, strict.Fragment);
            Assert.Equal(ordinary, Open(precise: false, defaultKeys));
            Assert.Equal(strict, Open(precise: true, preciseKeys));
            Assert.Empty(fixture.ShaderApi.Destroyed);
        }
        finally { fixture.Modules.DestroyAll(); }

        Assert.Equal(new[] { ordinary.Compute, ordinary.Vertex, ordinary.Fragment, strict.Compute, strict.Vertex }.Order(),
            fixture.ShaderApi.Destroyed.Order());
    }

    [Fact]
    public void BundledFxcKeepsPreciseVertexAndDefaultFragmentSettingsInItsDxbcCache()
    {
        if (OperatingSystem.IsWindows())
            VerifyBundledFxcOnWindows();
    }

    [SupportedOSPlatform("windows")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void VerifyBundledFxcOnWindows()
    {
        const uint flags = D3D11ShaderDebug.Optimized;
        const uint ieeeStrictness = 0x00002000u;
        var bundle = GpuShaderBundle.FromAssembly(typeof(PreciseShaderCompileTests).Assembly);
        var ordinary = bundle.Get("landing12Compute.vertex-default");
        var precise = bundle.Get("landing12Compute.vertex-precise");
        using var directory = new CacheDirectory();
        var cache = new D3D11DxbcCache(directory.Path);
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        using var scope = diagnostics.Use();

        var defaultPair = D3D11ShaderBuild.Program(ordinary, flags, cache);
        var precisePair = D3D11ShaderBuild.Program(precise, flags, cache);
        var records = diagnostics.GetRecords();
        var defaultVertex = Assert.Single(records, record => record.Stage == GpuShaderStages.Vertex && record.FxcFlags == flags);
        var preciseVertex = Assert.Single(records, record => record.Stage == GpuShaderStages.Vertex && record.FxcFlags == (flags | ieeeStrictness));
        var fragment = Assert.Single(records, record => record.Stage == GpuShaderStages.Fragment && !record.CacheHit);
        Assert.Equal("vs_5_0", preciseVertex.FxcProfile);
        Assert.Equal(precise.Vertex.EntryPoint, preciseVertex.EntryPoint);
        Assert.Equal(flags, fragment.FxcFlags);
        Assert.NotEqual(defaultVertex.SourceKey, preciseVertex.SourceKey);
        Assert.Equal(defaultPair.FragmentDxbc, precisePair.FragmentDxbc);
        Assert.Equal(defaultPair.VertexDxbc, cache.TryRead(defaultVertex.SourceKey));
        Assert.Equal(precisePair.VertexDxbc, cache.TryRead(preciseVertex.SourceKey));
        Assert.Equal(precisePair.FragmentDxbc, cache.TryRead(fragment.SourceKey));
    }

    static byte[] DriverModule(VulkanResourceFixture fixture, VulkanComputeShader shader)
    {
        string? artifact = Assert.Single(shader.DiagnosticIdentity.Stages).ShaderArtifactSha256.Sha256;
        return Assert.Single(fixture.ShaderApi.Created, bytes => Convert.ToHexStringLower(SHA256.HashData(bytes)) == artifact);
    }
}
