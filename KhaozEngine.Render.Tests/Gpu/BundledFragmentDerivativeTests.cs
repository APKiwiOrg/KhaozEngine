using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledFragmentDerivativeTests
{
    static readonly HashSet<string> CheckedFamilies = BundledRender3DFragmentKeys.All()
        .Where(key => key.Discards).Select(key => Family(key.Id)).Append("ground").ToHashSet(StringComparer.Ordinal);

    public static IEnumerable<object[]> GroundKeys()
        => BundledRender3DFragmentKeys.GroundKeys().Select(key => new object[] { key.Id, key.Variant });

    internal static IReadOnlyList<string> FoliageCasterIds => BundledRender3DFragmentKeys.FoliageCasterIds;

    internal static IEnumerable<(string Id, string Variant)> FoliageKeys() => BundledRender3DFragmentKeys.FoliageKeys();

    public static IEnumerable<object[]> FragmentKeys()
        => BundledRender3DFragmentKeys.All().Where(key => ChecksDerivatives(key.Id))
            .Select(key => new object[] { key.Id, key.Variant });

    [Fact]
    public void RosterCoversGroundAndEveryFragmentFamilyThatDiscards()
    {
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        var actual = bundle.Programs.Where(program => ChecksDerivatives(program.Id))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(FragmentKeys().Select(row => ((string)row[0], (string)row[1])).Order(), actual.Order());
    }

    [Theory, MemberData(nameof(FragmentKeys))]
    public void FragmentDerivativesRequireUniformExecution(string id, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(Render3DShaderBundle.Get(id, variant));
    }

    static bool ChecksDerivatives(string id) => CheckedFamilies.Contains(Family(id));

    static string Family(string id) => id.Split('.', 2)[0];
}
