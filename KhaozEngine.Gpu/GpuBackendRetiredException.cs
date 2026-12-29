using System;

namespace KhaozEngine.Gpu
{
    /// <summary>Thrown when code names a retired <see cref="GpuBackendKind"/> to create a device. A stored preference or an environment token is redirected instead.</summary>
    public sealed class GpuBackendRetiredException : InvalidOperationException
    {
        /// <summary>The refusal reason. Null only for a consumer-created instance built through a
        /// message-only constructor outside the engine.</summary>
        public GpuBackendRetiredRefusal? Reason { get; }

        /// <summary>Build a refusal with its structured reason and developer message.</summary>
        public GpuBackendRetiredException(GpuBackendRetiredRefusal reason, string message)
            : base(message) => Reason = reason;

        /// <summary>Build a refusal with its structured reason, developer message and original failure.</summary>
        public GpuBackendRetiredException(GpuBackendRetiredRefusal reason, string message, Exception inner)
            : base(message, inner) => Reason = reason;

        /// <summary>The release that retired the implementation. Null for a consumer-created message-only instance.</summary>
        public Version? RetirementVersion { get; init; }

        /// <summary>The retired backend that was named.</summary>
        public GpuBackendKind Backend { get; init; }

        /// <summary>The live backend that runs in its place, which is what the caller should name instead.</summary>
        public GpuBackendKind Replacement { get; init; }

        /// <summary>The exception as the creation path throws it, with the message built from the pair.</summary>
        public GpuBackendRetiredException(GpuBackendKind backend, GpuBackendKind replacement)
            : this(GpuBackendRetiredRefusal.BackendRetired, BuildMessage(backend, replacement))
        {
            Backend = backend;
            Replacement = replacement;
            RetirementVersion = GpuBackendSelector.RetirementVersionOf(backend);
        }

        /// <summary>Standard message constructor. Both properties are left at their defaults.</summary>
        public GpuBackendRetiredException(string message) : base(message)
        {
        }

        /// <summary>Standard message plus inner-exception constructor. Both properties are left at their
        /// defaults.</summary>
        public GpuBackendRetiredException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        internal static string BuildMessage(GpuBackendKind backend, GpuBackendKind replacement)
            => $"GpuBackendKind.{backend} is retired. It named "
                + $"{GpuBackendSelector.RemovedImplementationOf(backend)}. The member is kept so a stored graphics "
                + "preference written by an older build still loads, and it has no implementation behind it: name "
                + $"GpuBackendKind.{replacement} instead. A retired backend arriving as a STORED PREFERENCE or as a "
                + "KE_GRAPHICS_BACKEND token is redirected onto that replacement automatically, so this exception "
                + "means a caller named the retired member in code.";
    }
}
