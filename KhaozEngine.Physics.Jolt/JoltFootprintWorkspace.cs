using System;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltFootprintWorkspace
{
    [ThreadStatic] private static JoltFootprintWorkspace? t_available;

    internal SupportFootprintProof Proof { get; } = new();
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();

    internal static JoltFootprintWorkspace Rent()
    {
        var workspace = t_available;
        t_available = null;
        return workspace ?? new();
    }

    internal void Return() => t_available = this;
}
