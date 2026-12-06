using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class ReferenceShaderIndependenceTests
{
    static readonly Lazy<Dictionary<string, string[]>> ReferenceDependencies = new(() =>
    {
        var assembly = typeof(ReferenceShaderIndependenceTests).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + ".reference-shader-dependencies.json");
        Assert.NotNull(stream);
        var report = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream);
        Assert.NotNull(report);
        return report;
    });

    public static TheoryData<string, string[]> ReferenceModules => new()
    {
        { "landing12Graphics/outlineComposite.slang", [] },
        { "landing12Graphics/outlineMasks.slang", ["landing12Graphics/outlineReference.slang"] },
        { "landing12Graphics/outlineHull.slang", ["landing12Graphics/outlineReference.slang"] },
        { "landing12Graphics/outlineReference.slang", [] },
        { "landing12Scene/gatherOracle.slang", [] },
        { "temporalVisibilityProbe/classifier.slang", ["khaoz/temporalCaseFixture.slang", "temporalVisibilityProbe/referenceFullscreen.slang"] },
        { "temporalVisibilityProbe/gatherOracle.slang", ["landing12Scene/gatherOracle.slang", "temporalVisibilityProbe/referenceFullscreen.slang"] },
        { "temporalVisibilityProbe/halfMoment.slang", ["temporalVisibilityProbe/referenceFullscreen.slang"] },
        { "temporalVisibilityProbe/preciseLock.slang", ["temporalVisibilityProbe/referenceFullscreen.slang"] },
        { "temporalVisibilityProbe/referenceFullscreen.slang", [] },
    };

    [Fact]
    public void TheDependencyReportCoversEveryReferenceModule()
    {
        Assert.Equal(ReferenceModules.Select(row => (string)row[0]).Order(StringComparer.Ordinal),
            ReferenceDependencies.Value.Keys.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(ReferenceModules))]
    public void ReferenceShadersUseOnlyTheirAllowedDependencies(string file, string[] allowedModules)
    {
        string[] unexpected = ReferenceDependencies.Value[file].Except(allowedModules, StringComparer.Ordinal).ToArray();
        Assert.True(unexpected.Length == 0, $"{file} loads {string.Join(", ", unexpected)}.");
    }
}
