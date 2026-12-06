using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledFragmentDerivativeTests
{
    const string BundleSuffix = ".khaoz.shaders.json";
    const string NegativePrefix = "landing12Readers.derivative-negative-";

    static readonly Lazy<Dictionary<string, GpuShaderBundle>> Bundles = new(() =>
    {
        var bundles = ShippedShaderBundles.Names.ToDictionary(name => name,
            name => GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(name)), StringComparer.Ordinal);
        var assembly = typeof(BundledFragmentDerivativeTests).Assembly;
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.EndsWith(BundleSuffix, StringComparison.Ordinal)) continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            bundles.Add(name[..^BundleSuffix.Length], GpuShaderBundle.Load(stream, name));
        }
        return bundles;
    });

    static IEnumerable<(string Bundle, string Id, string Variant)> GraphicsKeys()
        => Bundles.Value.SelectMany(bundle => bundle.Value.Programs.Select(program =>
            (bundle.Key, program.Id, program.Variant)));

    public static TheoryData<string, string, string> FragmentKeys()
    {
        var cases = new TheoryData<string, string, string>();
        foreach (var (bundle, id, variant) in GraphicsKeys())
            if (!id.StartsWith(NegativePrefix, StringComparison.Ordinal))
                cases.Add(bundle, id, variant);
        return cases;
    }

    [Fact]
    public void OnlyDeliberateNegativeFixturesAreExcluded()
    {
        (string Fixture, string Variant)[] fixtures =
        [
            ("branch", "varying"),
            ("counted", "varying"),
            ("exit", "implicit"),
            ("exit", "implicit-callee"),
            ("exit", "offset"),
            ("exit", "offset-callee"),
            ("exit", "shadow"),
            ("exit", "shadow-callee"),
            ("kill", ""),
            ("loop", "callee"),
            ("loop", "inline"),
            ("query", ""),
            ("return", ""),
            ("switch", "fallthrough"),
            ("switch", "local-exit"),
            ("switch", "shared-case"),
        ];

        string testBundle = typeof(BundledFragmentDerivativeTests).Assembly.GetName().Name!;
        var excluded = fixtures.Select(fixture => (testBundle, NegativePrefix + fixture.Fixture, fixture.Variant));
        var checkedKeys = FragmentKeys().Select(row => ((string)row[0], (string)row[1], (string)row[2]));
        Assert.Equal(GraphicsKeys().Order(), checkedKeys.Concat(excluded).Order());
    }

    [Theory, MemberData(nameof(FragmentKeys))]
    [Trait("Issue", "1984")]
    public void FragmentDerivativesRequireUniformExecution(string bundle, string id, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(Bundles.Value[bundle].Get(id, variant));
    }
}
