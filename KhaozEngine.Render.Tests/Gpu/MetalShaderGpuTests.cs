using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks native Metal compilation, entry-point lookup and shader lifetime.</summary>
    [Collection("NativeDeviceLifecycle")]
    public sealed class MetalShaderGpuTests
    {
        readonly ITestOutputHelper _output;

        public MetalShaderGpuTests(ITestOutputHelper output) => _output = output;

        /// <summary>
        /// Every shipped graphics program compiles on the device, under the pinned options, with both stages'
        /// functions resolving by the name the emission gave them. This is the whole corpus rather than a sample,
        /// because the failure it guards against is per-program: one shader using a construct Metal rejects under
        /// <c>languageVersion</c> 3.2 would be invisible in a sample of three.
        /// </summary>
        [GpuFact]
        public void EveryShippedGraphicsProgram_CompilesOnTheDeviceUnderThePinnedOptions()
        {
            if (!Available()) return;

            using IGpuDevice device = MetalTestProvider.CreateHeadless();
            var stopwatch = Stopwatch.StartNew();
            int programs = 0;

            foreach (var (assembly, program) in ShippedShaderBundles.GraphicsEntries())
            {
                using IGpuShaderSet set = device.Factory.CreateShaders(program);
                set.EnsureCompilationReady();
                if (!MetalTestProvider.IsCandidate) RequireFunctions(set, $"{assembly}/{program.Id}/{program.Variant}");
                programs++;
            }

            stopwatch.Stop();
            _output.WriteLine($"{programs} graphics programs compiled in {stopwatch.ElapsedMilliseconds} ms");
            Assert.True(programs > 30, "the shipped-program walk found almost nothing.");

            static void RequireFunctions(IGpuShaderSet set, string name)
            {
                var metal = Assert.IsType<MetalShaderSet>(set);
                Assert.Equal(2, metal.Stages.Count);
                Assert.False(metal.FunctionFor(MetalShaderStage.Vertex).IsNull, name + " vertex");
                Assert.False(metal.FunctionFor(MetalShaderStage.Fragment).IsNull, name + " fragment");
            }
        }

        [GpuTheory]
        [MemberData(nameof(ShippedShaderBundles.ComputeCases), MemberType = typeof(ShippedShaderBundles))]
        public void EveryBundledComputeVariant_CompilesAndReportsItsOwnWorkgroupSize(string assembly, string id, string variant)
        {
            if (!Available()) return;

            var program = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assembly)).GetCompute(id, variant);
            using IGpuDevice device = MetalTestProvider.CreateHeadless();
            using IGpuComputeShader shader = device.Factory.CreateComputeShader(program);
            if (!MetalTestProvider.IsCandidate)
                Assert.False(Assert.IsType<MetalComputeShader>(shader).Function.IsNull);
            Assert.Equal((program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ),
                (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
        }

        [GpuTheory]
        [InlineData(ShaderValidationRefusal.MetalLibraryRejected)]
        [InlineData(ShaderValidationRefusal.MetalLibraryFunctionMissing)]
        public void BundledComputeRefusalNamesTheStageAndEntry(ShaderValidationRefusal expected)
        {
            if (!Available()) return;

            using IGpuDevice device = MetalTestProvider.CreateHeadless();
            var canonical = GpuShaderBundle.FromAssembly(typeof(MetalShaderGpuTests).Assembly).GetCompute("metal-dispatch");
            bool invalidSource = expected == ShaderValidationRefusal.MetalLibraryRejected;
            var code = new GpuShaderStageCode(
                invalidSource ? canonical.Compute.EntryPoint : "absentKernel",
                canonical.Compute.Spirv, invalidSource ? "this is not Metal source" : canonical.Compute.Msl,
                canonical.Compute.Hlsl);
            var program = new GpuComputeProgram(canonical.Id, canonical.Variant, code, canonical.Bindings, 64, 1, 1);

            var failure = Assert.Throws<ShaderValidationException>(() => device.Factory.CreateComputeShader(program));
            Assert.Equal(expected, failure.Reason);
            Assert.Equal(program.Id, failure.Label);
            Assert.Equal(GpuShaderStages.Compute, failure.Stage);
            Assert.Equal(code.EntryPoint, failure.EntryPoint);
            if (invalidSource)
            {
                Assert.Equal("bundled MSL", failure.SourceOrigin);
                Assert.False(failure.NativeDiagnosticMissing);
                Assert.False(string.IsNullOrWhiteSpace(failure.Diagnostic));
            }
            else
            {
                Assert.Equal("M-S5", failure.Policy);
            }

            using IGpuComputeShader valid = device.Factory.CreateComputeShader(canonical);
        }

        [GpuTheory]
        [InlineData(16384u, 1u, 0u)]
        [InlineData(64u, 64u, 1u)]
        public void ComputePipelineRefusesAnOversizedLocalGroup(uint x, uint y, uint axis)
        {
            if (!Available()) return;

            using IGpuDevice device = MetalTestProvider.CreateHeadless();
            IGpuResourceFactory factory = device.Factory;
            var canonical = GpuShaderBundle.FromAssembly(typeof(MetalShaderGpuTests).Assembly).GetCompute("metal-dispatch");
            var program = new GpuComputeProgram(canonical.Id, canonical.Variant, canonical.Compute, canonical.Bindings, x, y, 1);
            using IGpuComputeShader shader = factory.CreateComputeShader(program);
            using IGpuResourceLayout layout = factory.CreateResourceLayout(new(
                new GpuResourceLayoutElement("Data", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));

            var failure = Assert.Throws<ShaderValidationArgumentException>(() => factory.CreateComputePipeline(new(shader, layout)));
            Assert.Equal(ShaderValidationRefusal.WorkgroupDimensionInvalid, failure.Reason);
            Assert.Equal(GpuShaderStages.Compute, failure.Stage);
            Assert.Equal(axis, failure.WorkgroupAxis);
            Assert.Equal(axis == 0 ? x : y, failure.RejectedValue);
        }

        [GpuFact]
        public void MslMetalRejects_CarriesMetalsOwnDiagnostic()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var canonical = ComputeProbe();
            var broken = new GpuShaderStageCode(canonical.Compute.EntryPoint, canonical.Compute.Spirv,
                "this is not Metal source", canonical.Compute.Hlsl);
            var rejected = WithStage(canonical, broken);

            var error = Assert.Throws<ShaderValidationException>(() => device.Factory.CreateComputeShader(rejected));

            Assert.Equal(ShaderValidationRefusal.MetalLibraryRejected, error.Reason);
            Assert.Equal(canonical.Id, error.Label);
            Assert.Equal(GpuShaderStages.Compute, error.Stage);
            Assert.Equal(canonical.Compute.EntryPoint, error.EntryPoint);
            Assert.Equal("bundled MSL", error.SourceOrigin);
            Assert.False(error.NativeDiagnosticMissing);
            Assert.False(string.IsNullOrWhiteSpace(error.Diagnostic));

            using IGpuComputeShader valid = device.Factory.CreateComputeShader(canonical);
        }

        [GpuTheory]
        [InlineData(ShaderValidationRefusal.MetalLibraryRejected)]
        [InlineData(ShaderValidationRefusal.MetalLibraryFunctionMissing)]
        public void BundledGraphicsRefusalNamesTheStageAndEntry(ShaderValidationRefusal expected)
        {
            if (!Available()) return;

            using IGpuDevice device = MetalTestProvider.CreateHeadless();
            var canonical = GpuShaderBundle.FromAssembly(typeof(MetalShaderGpuTests).Assembly).Get("msaa-solid");
            bool invalidSource = expected == ShaderValidationRefusal.MetalLibraryRejected;
            var vertex = new GpuShaderStageCode(
                invalidSource ? canonical.Vertex.EntryPoint : "absentVertex",
                canonical.Vertex.Spirv, invalidSource ? "this is not Metal source" : canonical.Vertex.Msl,
                canonical.Vertex.Hlsl);
            var program = new GpuShaderProgram(canonical.Id, canonical.Variant, canonical.VertexPreciseMath,
                vertex, canonical.Fragment, canonical.Bindings);

            var failure = Assert.Throws<ShaderValidationException>(() => device.Factory.CreateShaders(program));
            Assert.Equal(expected, failure.Reason);
            Assert.Equal(program.Id, failure.Label);
            Assert.Equal(GpuShaderStages.Vertex, failure.Stage);
            Assert.Equal(vertex.EntryPoint, failure.EntryPoint);
            if (invalidSource)
            {
                Assert.Equal("bundled MSL", failure.SourceOrigin);
                Assert.False(failure.NativeDiagnosticMissing);
                Assert.False(string.IsNullOrWhiteSpace(failure.Diagnostic));
            }
            else
            {
                Assert.Equal("M-S5", failure.Policy);
            }

            using IGpuShaderSet valid = device.Factory.CreateShaders(canonical);
        }

        [GpuFact]
        public void AnEntryPointNameTheLibraryDoesNotCarry_IsItsOwnFailure()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var canonical = ComputeProbe();
            const string absentEntry = "notTheEntryPoint";
            var broken = new GpuShaderStageCode(absentEntry, canonical.Compute.Spirv,
                canonical.Compute.Msl, canonical.Compute.Hlsl);
            var rejected = WithStage(canonical, broken);

            var error = Assert.Throws<ShaderValidationException>(() => device.Factory.CreateComputeShader(rejected));

            Assert.Equal(ShaderValidationRefusal.MetalLibraryFunctionMissing, error.Reason);
            Assert.Equal(canonical.Id, error.Label);
            Assert.Equal(GpuShaderStages.Compute, error.Stage);
            Assert.Equal(absentEntry, error.EntryPoint);
            Assert.Equal("M-S5", error.Policy);

            using IGpuComputeShader valid = device.Factory.CreateComputeShader(canonical);
        }

        static GpuComputeProgram ComputeProbe()
            => GpuShaderBundle.FromAssembly(typeof(MetalShaderGpuTests).Assembly).GetCompute("landing12Metal.empty-compute");

        static GpuComputeProgram WithStage(GpuComputeProgram program, GpuShaderStageCode stage)
            => new(program.Id, program.Variant, stage, program.Bindings, program.ThreadGroupSizeX,
                program.ThreadGroupSizeY, program.ThreadGroupSizeZ, program.PreciseMath);

        /// <summary>
        /// The disposal contract: a set releases its functions and libraries once, a second Dispose is a no-op,
        /// and asking a disposed set for a function says so rather than handing back a released handle. Nothing
        /// downstream should ever do that, which is exactly why it is checked here rather than assumed.
        /// </summary>
        [GpuFact]
        public void ADisposedShaderSet_RefusesRatherThanHandingBackAReleasedFunction()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var program = Render3DShaderBundle.Get("temporal.resolve", "checked");
            IGpuShaderSet set = device.Factory.CreateShaders(program);
            var metal = (MetalShaderSet)set;

            set.Dispose();
            set.Dispose();

            Assert.Empty(metal.Stages);
            var error = Assert.Throws<MetalShaderFunctionException>(() => metal.FunctionFor(MetalShaderStage.Vertex));
            Assert.Equal(MetalShaderFunctionRefusal.FunctionReleased, error.Reason);
            Assert.Equal(GpuShaderStages.Vertex, error.Stage);
            Assert.Equal("shader set", error.ResourceKind);
        }

        static IGpuDevice CreateHeadless() => new MetalBackendProvider().CreateHeadless().Device;

        [SupportedOSPlatformGuard("macos")]
        bool Available()
        {
            if (!KhaozEngineMetal.IsPlatformSupported)
            {
                // KE_METAL_REQUIRED=1 turns this into a throw on the leg that declared a device mandatory.
                MetalDormancy.ThrowIfRequired("this is not macOS at all");
                _output.WriteLine("dormant: not macOS, so there is no Metal device to compile shaders on.");
                return false;
            }

            string? missing = MetalSupportProbe.MissingRequirement();
            if (missing is null) return true;

            MetalDormancy.ThrowIfRequired(missing);
            _output.WriteLine("dormant: this machine cannot run the native Metal backend (" + missing + ").");
            return false;
        }
    }
}
