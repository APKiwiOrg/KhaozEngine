using KhaozEngine.Gpu.TestKit;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// The <see cref="TheoryAttribute"/> sibling of <see cref="GpuFactAttribute"/>: a data-driven GPU test gated on
    /// the same <c>KE_GPU_TESTS</c> environment variable through <see cref="GpuTestGate"/>, so the two attributes
    /// cannot drift apart on when a GPU test runs.
    /// </summary>
    [TraitDiscoverer(GpuDeviceTraitDiscoverer.TypeName, GpuDeviceTraitDiscoverer.AssemblyName)]
    public sealed class GpuTheoryAttribute : TheoryAttribute, ITraitAttribute
    {
        public GpuTheoryAttribute()
        {
            string? reason = GpuTestGate.SkipReason();
            if (reason != null) Skip = reason;
        }

        /// <summary>Use the fact's existing cached capability probe and skip policy for a parameterized MSAA check.</summary>
        public bool RequiresFourSampleMsaa
        {
            get => _requiresFourSampleMsaa;
            set
            {
                _requiresFourSampleMsaa = value;
                if (value && Skip == null)
                    Skip = new GpuFactAttribute { RequiresFourSampleMsaa = true }.Skip;
            }
        }

        bool _requiresFourSampleMsaa;
    }
}
