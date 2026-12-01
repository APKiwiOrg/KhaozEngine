using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal readonly record struct FoliageFxcKey(string Id, string Variant)
{
    internal static IEnumerable<FoliageFxcKey> All => BundledFragmentDerivativeTests.FragmentKeys()
        .Select(row => new FoliageFxcKey((string)row[0], (string)row[1]))
        .Where(key => key.Id.StartsWith("foliage.", StringComparison.Ordinal));

    internal static IEnumerable<FoliageFxcKey> Opaque => All.Where(key => key.IsOpaque);
    internal bool IsOpaque => Id is "foliage.opaque" or "foliage.opaque-motion"
        or "foliage.prepared-opaque" or "foliage.prepared-opaque-motion";
    internal bool IsCaster => BundledFragmentDerivativeTests.FoliageCasterIds.Contains(Id);
    internal bool HasMotion => Id.EndsWith("-motion", StringComparison.Ordinal);
    internal string FixtureName => Variant.Length == 0 ? Id : Id + "." + Variant;

    internal GpuShaderProgram Load() => Render3DShaderBundle.Get(Id, Variant);

    internal static string HlslPin(GpuShaderProgram program) =>
        $"{program.Vertex.EntryPoint}|{Sha256(program.Vertex.Hlsl)}|" +
        $"{program.Fragment.EntryPoint}|{Sha256(program.Fragment.Hlsl)}";

    static string Sha256(string hlsl) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hlsl)));
}
