using System.Collections.Generic;

namespace KhaozEngine.Tests.Physics;

internal static class JoltPlanarCertificateBaseline
{
    // ABI 25 ARM64 capture from c51b8dd25a337577f2d9f57f13b64a5485549de2 with capture patch SHA-256
    // 46ef41789b4f57ed306c9a17356c1cf6362a8de569ebf7dd4cf70b9e55a1cb7a.
    internal static IReadOnlyList<string> CostRows { get; } = ["stairs box", "stairs hull"];
}
