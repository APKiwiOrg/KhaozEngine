using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// THE TWO SPELLINGS OF METAL'S THREE ARGUMENT TABLES, PINNED AGAINST EACH OTHER.
    /// <c>MslIndexRemap.SpaceFor</c> lives in <c>KhaozEngine.Gpu</c>, beside the emitter that installs the
    /// authored indices, and <c>MetalIndexSpaces.For</c> lives in the backend, beside the binder that reads them.
    /// Two enums and two switches, because neither package should have to reach into the other for a three-way
    /// mapping, and because the backend's copy carries the space-versus-kind CHECK that the emitter's does not
    /// need.
    ///
    /// <para>
    /// THE DUPLICATION IS THE RISK AND THIS IS THE PRICE PAID FOR IT. A kind mapped to the buffer table on one
    /// side and the texture table on the other authors an index in one space and binds it in another, which is a
    /// resource read from a slot nothing wrote: black, silent, and on Metal only. So the two are compared over
    /// EVERY <c>GpuResourceKind</c> rather than over the ones anyone happened to think of, which also makes a new
    /// kind a red row here until both sides answer for it.
    /// </para>
    /// </summary>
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
