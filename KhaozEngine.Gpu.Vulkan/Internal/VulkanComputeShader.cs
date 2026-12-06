using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>A compiled kernel whose Vulkan module belongs to the device cache.</summary>
    internal sealed class VulkanComputeShader : IGpuComputeShader
    {
        VulkanComputeShader(ulong module, VulkanShaderIdentity identity, GpuComputeProgram program)
        {
            Module = module;
            DiagnosticIdentity = identity;
            Program = program;
            (ThreadGroupSizeX, ThreadGroupSizeY, ThreadGroupSizeZ) =
                (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
        }

        internal static VulkanComputeShader FromSpirv(VulkanShaderModuleCache modules, GpuComputeProgram program)
        {
            ArgumentNullException.ThrowIfNull(modules);
            ArgumentNullException.ThrowIfNull(program);
            ReadOnlySpan<byte> spirv = program.Compute.Spirv.Span;
            if (program.PreciseMath)
                spirv = SpirvPreciseMath.Declare(spirv.ToArray());
            VulkanShaderIdentity identity = VulkanShaderIdentity.Program(program, spirv);
            ulong module = modules.GetOrCreate(spirv);
            return new VulkanComputeShader(module, identity, program);
        }

        internal GpuComputeProgram? Program { get; }

        internal VulkanShaderIdentity DiagnosticIdentity { get; }

        /// <summary>The SHARED <c>VkShaderModule</c>, which a compute pipeline names.</summary>
        internal ulong Module { get; }

        /// <inheritdoc/>
        public uint ThreadGroupSizeX { get; }

        /// <inheritdoc/>
        public uint ThreadGroupSizeY { get; }

        /// <inheritdoc/>
        public uint ThreadGroupSizeZ { get; }

        /// <summary>True once disposed. Nothing native is released either way.</summary>
        internal bool IsDisposed { get; private set; }

        /// <summary>Release nothing. The module is shared and the cache ends it at device teardown. Idempotent.
        /// </summary>
        public void Dispose() => IsDisposed = true;

        /// <summary>A compute shader this backend compiled, refused by name for anything else. The compute twin of
        /// <see cref="VulkanShaderSet.Require"/>, and row 13's compute pipeline is the caller.</summary>
        internal static VulkanComputeShader Require(IGpuComputeShader? shader, string what)
            => shader as VulkanComputeShader
                ?? throw new GpuResourceOwnershipArgumentException(shader is null ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
                    $"The compute shader handed to {what} was not compiled by the native Vulkan backend, so it "
                    + "holds no VkShaderModule. Compile shaders through the same IGpuDevice.Factory the pipeline "
                    + "is being created from.",
                    nameof(shader))
                {
                    ExpectedBackend = GpuBackendKind.VulkanNative,
                    ActualType = shader?.GetType(),
                    ExpectedType = typeof(VulkanComputeShader),
                    Context = what,
                    ResourceKind = "compute shader",
                };
    }
}
