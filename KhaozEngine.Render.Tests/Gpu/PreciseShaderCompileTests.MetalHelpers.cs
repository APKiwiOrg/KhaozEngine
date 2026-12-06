using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class PreciseShaderCompileTests
    {
        public static IEnumerable<object[]> HistoricalCoverageGraphics() => HistoricalCoveragePrograms.Programs();
        public static IEnumerable<object[]> CarryKernels() => CoverageCarryKernelTests.Stages();

        [Fact]
        public void CoverageHelperGuardCoversEveryProgramAndKernel()
        {
            Assert.Equal(new[] { "cascade", "cascade-complement", "cascade-dissolve", "dissolve", "main", "motion",
                "motion-dissolve", "outline-full", "outline-visible", "point", "point-complement", "point-dissolve" },
                HistoricalCoverageGraphics().Select(p => (string)p[0]).Order());
            Assert.Equal(new[] { "CoverageCarrySkin", "CoverageCarryTransport", "CoverageCarryBasis", "CoverageCarryGather", "CoverageCarryPublish" },
                CoverageCarryShaders.Kernels.Select(k => k.Name));
            Assert.Equal(Enumerable.Range(0, CoverageCarryShaders.Kernels.Count), CarryKernels().Select(p => (int)p[0]));
        }

        [Theory]
        [MemberData(nameof(CarryKernels))]
        public void CarryKernelsShipPreciseMetalArithmetic(int stage)
        {
            var program = CoverageCarryKernelTests.Program(stage);
            var built = MetalBundledProgram.Msl(program);
            string emitted = built.StageOf(MetalShaderStage.Compute).Msl;
            Assert.Equal(program.Compute.Msl, emitted);
            Assert.Equal(SpirvLocalSize.Parse(program.Compute.Spirv.ToArray(), program.Id),
                (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ));
            if (stage == 4) Assert.DoesNotContain("fma(", emitted);
            else Assert.Contains("fma(", emitted);
            Assert.DoesNotContain("[[clang::optnone]]", emitted);
        }

        void AssertInlinableHelpers(string msl, bool expectHelpers = true)
        {
            _output.WriteLine(msl);
            if (expectHelpers) Assert.Contains("[[clang::always_inline]]", msl);
            else Assert.DoesNotContain("[[clang::always_inline]]", msl);
            Assert.DoesNotContain("[[clang::optnone]]", msl);
        }

    }
}
