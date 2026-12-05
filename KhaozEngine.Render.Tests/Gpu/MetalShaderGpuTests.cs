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
    /// <summary>
    /// THE SHADER PATH'S DEVICE HALF, ON REAL HARDWARE. Almost all of row 9 is device-free and asserted over
    /// every shipped program on every leg (<see cref="MetalShaderIndexTableTests"/>), which leaves exactly two
    /// claims a device has to settle: that Metal ACCEPTS the MSL this engine emits under the pinned compile
    /// options, and that the entry-point name read out of that MSL is the name the compiled library actually
    /// carries.
    ///
    /// <para>
    /// THE SECOND ONE IS THE INTERESTING ONE (M-S5). SPIRV-Cross renames the GLSL <c>main</c> because <c>main</c>
    /// is reserved in MSL, and the incumbent got the resulting name from a Veldrid layer this backend does not
    /// have. So the backend reads it, and <c>-newFunctionWithName:</c> answering non-nil is the only thing that
    /// proves the read was right. A wrong name is not a compile error: the library builds and the function is
    /// nil, which is why that is a separate refusal in <c>MetalShaderCompiler</c> rather than folded into the
    /// compile failure.
    /// </para>
    /// <para>
    /// AND THIS IS WHERE THE MANAGED-TO-NATIVE <c>NSString</c> DIRECTION RUNS. It landed with this row and had no
    /// caller before it, and <c>NSString</c>'s own header records why an unexercised interop prototype is the one
    /// kind of dead code in that folder that can corrupt memory.
    /// </para>
    /// <para>
    /// Dormant off macOS rather than skipped, which is phase 3's row-19 lesson: under <c>KE_GPU_TESTS=1</c> the
    /// Vulkan and Direct3D 11 legs run this assembly in strict mode where a skip is a failure.
    /// </para>
    /// </summary>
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

        /// <summary>
        /// MSL Metal REJECTS carries Metal's own message rather than an unexplained nil. The MSL that fails is
        /// SPIRV-Cross output rather than anything the caller wrote, so the diagnostic is the only route back to
        /// the GLSL, which is why this asserts on the content of the message and not just on the throw.
        /// <para>
        /// DRIVEN THROUGH A HAND-BUILT PROGRAM, because no shipped GLSL can reach it: a source that is not GLSL
        /// dies in the front end (the row below), and a source that IS GLSL cross-compiles to MSL Metal accepts.
        /// So the device-refusal branch has no coverage at all unless the emission is constructed, and an
        /// uncovered error path is one that says something wrong the first time it fires.
        /// </para>
        /// </summary>
        [GpuFact]
        public void MslMetalRejects_CarriesMetalsOwnDiagnostic()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var metalDevice = (MetalGpuDevice)device;
            var compiler = new MetalShaderCompiler(metalDevice.Handle, metalDevice.Liveness, metalDevice.IndexTables);

            ShaderValidationException error = Rejected(
                compiler, HandBuilt("#include <metal_stdlib>\nthis is not MSL\n", "main0"));

            _output.WriteLine(error.Message);
            Assert.Equal(ShaderValidationRefusal.MetalLibraryRejected, error.Reason);
            Assert.Equal(GpuShaderStages.Compute, error.Stage);
            Assert.Equal("main0", error.EntryPoint);
            Assert.Equal("SPIRV-Cross output", error.SourceOrigin);
            Assert.False(error.NativeDiagnosticMissing);
            Assert.False(string.IsNullOrWhiteSpace(error.Diagnostic));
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

        /// <summary>
        /// AND A LIBRARY THAT COMPILES UNDER A NAME THE PARSE GOT WRONG IS A DIFFERENT FAILURE (M-S5), which is
        /// why <c>MetalShaderCompiler</c> keeps the two apart. This one is not a compile error at all: the
        /// library builds and <c>-newFunctionWithName:</c> answers nil.
        /// </summary>
        [GpuFact]
        public void AnEntryPointNameTheLibraryDoesNotCarry_IsItsOwnFailure()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var metalDevice = (MetalGpuDevice)device;
            var compiler = new MetalShaderCompiler(metalDevice.Handle, metalDevice.Liveness, metalDevice.IndexTables);

            const string valid = "#include <metal_stdlib>\nusing namespace metal;\n"
                + "kernel void main0(uint i [[thread_position_in_grid]]) { }\n";

            ShaderValidationException error = Rejected(compiler, HandBuilt(valid, "notTheEntryPoint"));

            _output.WriteLine(error.Message);
            Assert.Equal(ShaderValidationRefusal.MetalLibraryFunctionMissing, error.Reason);
            Assert.Equal(GpuShaderStages.Compute, error.Stage);
            Assert.Equal("notTheEntryPoint", error.EntryPoint);
            Assert.Equal("M-S5", error.Policy);
        }

        /// <summary>GLSL the FRONT END rejects never reaches the device, and its message names the stage that
        /// failed. The other half of the pair above, so a reader can tell the two failures apart.</summary>
        [GpuFact]
        public void GlslTheFrontEndRejects_NeverReachesTheDevice()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();

            ShaderValidationException error = Assert.Throws<ShaderValidationException>(
                () => device.Factory.CreateShadersFromSpirv("not glsl at all", "nor this"));

            _output.WriteLine(error.Message);
            Assert.Equal(ShaderValidationRefusal.FrontEndCompileFailed, error.Reason);
            Assert.Equal(GpuShaderStages.Vertex, error.Stage);
            Assert.Equal("SPIR-V", error.Target);
            Assert.DoesNotContain("rejected the emitted MSL", error.Message, StringComparison.Ordinal);
        }

        // The compile driven from a method that is itself macOS-only, because CA1416's guard analysis does not
        // follow [SupportedOSPlatformGuard] into a lambda, and the assertion needs one.
        [SupportedOSPlatform("macos")]
        static ShaderValidationException Rejected(MetalShaderCompiler compiler, MetalMslProgram program)
            => Assert.Throws<ShaderValidationException>(() => compiler.CompileOnMacOs(program));

        // A program with no resources at all, so the index table is trivially empty and the only thing under test
        // is the device compile. Built directly rather than through MetalShaderBuild, which is the point.
        static MetalMslProgram HandBuilt(string msl, string entryPointName)
            => new(
                new[] { new MetalMslStage(MetalShaderStage.Compute, entryPointName, msl) },
                MetalShaderIndexTable.Build(
                    Array.Empty<GpuResourceLayoutDescription>(),
                    new[]
                    {
                        new MetalStageResourceUse(MetalShaderStage.Compute, Array.Empty<MslResourceRef>()),
                    },
                    "hand-built"));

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
