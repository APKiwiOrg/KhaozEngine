using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks that the bundle writer and Metal binder agree on the compute storage-buffer slot.</summary>
    public sealed class MetalIndexSpaceAgreementTests
    {
        [Fact]
        public void AStorageWriteKeepsItsDeclaredWorkgroupSizeAndMetalSlot()
        {
            var kernel = GpuShaderBundle.FromAssembly(typeof(MetalIndexSpaceAgreementTests).Assembly)
                .GetCompute("landing12Metal.sized");
            var program = MetalBundledProgram.Msl(kernel);

            Assert.Equal(64u, kernel.ThreadGroupSizeX);
            Assert.True(program.Table.TryGetIndex(0, 0, MetalShaderStage.Compute, out MetalIndexTableEntry entry));
            Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Buffer, 0), entry);
        }
    }
}
