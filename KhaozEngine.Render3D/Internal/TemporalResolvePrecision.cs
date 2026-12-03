using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal
{
    /// <summary>Accumulation precision for the archived reference shaders.</summary>
    internal enum TemporalResolvePrecision
    {
        /// <summary>Single floats throughout.</summary>
        Full,

        /// <summary>The 3x3's range, reconstruction and weights in half floats.</summary>
        Half,
    }

    /// <summary>Selects the reference precision that matches the Slang bundle, with half accumulation on Metal and full accumulation on other backends.</summary>
    internal static class TemporalResolvePrecisionPolicy
    {
        /// <summary>The precision for a device.</summary>
        public static TemporalResolvePrecision For(IGpuDevice device) => For(device.Backend);

        /// <summary>The precision for a backend.</summary>
        public static TemporalResolvePrecision For(GpuBackendKind backend) =>
            backend.IsMetal() ? TemporalResolvePrecision.Half : TemporalResolvePrecision.Full;
    }
}
