using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Two compiled stage modules owned by the Vulkan device cache.</summary>
    internal sealed class VulkanShaderSet : IGpuShaderSetProgram
    {
        VulkanShaderSet(ulong vertexModule, ulong fragmentModule, VulkanShaderIdentity identity, GpuShaderProgram program)
        {
            VertexModule = vertexModule;
            FragmentModule = fragmentModule;
            DiagnosticIdentity = identity;
            Program = program;
        }

        /// <summary>A shader set over a compiled program's SPIR-V, whose entry point slangc names <c>main</c>.</summary>
        internal static VulkanShaderSet FromSpirv(VulkanShaderModuleCache modules, GpuShaderProgram program)
        {
            ArgumentNullException.ThrowIfNull(modules);
            ArgumentNullException.ThrowIfNull(program);
            ReadOnlySpan<byte> vertexSpirv = program.Vertex.Spirv.Span;
            ReadOnlySpan<byte> fragmentSpirv = program.Fragment.Spirv.Span;
            SpirvValidation.RequireLength(vertexSpirv.Length);
            SpirvValidation.RequireLength(fragmentSpirv.Length);
            // slangc omits the SPIR-V float-controls mode.
            if (program.VertexPreciseMath)
                vertexSpirv = SpirvPreciseMath.Declare(vertexSpirv.ToArray());
            VulkanShaderIdentity identity = VulkanShaderIdentity.Program(program, vertexSpirv);
            ulong vertex = modules.GetOrCreate(vertexSpirv);
            ulong fragment = modules.GetOrCreate(fragmentSpirv);
            return new VulkanShaderSet(vertex, fragment, identity, program);
        }

        internal VulkanShaderIdentity DiagnosticIdentity { get; }

        /// <summary>The compiled program this set was loaded from.</summary>
        internal GpuShaderProgram? Program { get; }
        GpuShaderProgram? IGpuShaderSetProgram.Program => Program;

        /// <summary>The vertex stage's SHARED <c>VkShaderModule</c>, which a graphics pipeline names.</summary>
        internal ulong VertexModule { get; }

        /// <summary>The fragment stage's SHARED <c>VkShaderModule</c>.</summary>
        internal ulong FragmentModule { get; }

        /// <summary>True once disposed. Nothing native is released either way, and the flag exists so a test can
        /// tell "disposed and destroyed nothing" from "never disposed".</summary>
        internal bool IsDisposed { get; private set; }

        /// <summary>Release nothing. The modules are shared and the cache ends them at device teardown. Idempotent.
        /// </summary>
        public void Dispose() => IsDisposed = true;

        /// <summary>A shader set this backend compiled, refused by name for anything else. Row 13's pipeline
        /// creation is the caller: a set from another backend holds another backend's compiled modules, which is
        /// a refusal worth making by name rather than a cast that fails inside a create-info.</summary>
        internal static VulkanShaderSet Require(IGpuShaderSet? shaders, string what)
            => shaders as VulkanShaderSet
                ?? throw new GpuResourceOwnershipArgumentException(shaders is null ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
                    $"The shader set handed to {what} was not compiled by the native Vulkan backend, so it holds "
                    + "no VkShaderModule. Compile shaders through the same IGpuDevice.Factory the pipeline is "
                    + "being created from.",
                    nameof(shaders))
                {
                    ExpectedBackend = GpuBackendKind.VulkanNative,
                    ActualType = shaders?.GetType(),
                    ExpectedType = typeof(VulkanShaderSet),
                    Context = what,
                    ResourceKind = "shader set",
                };
    }
}
