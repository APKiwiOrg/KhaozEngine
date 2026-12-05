using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class Landing12GraphicsShaderBundleTests
{
    static readonly Lazy<Dictionary<string, string[]>> ReferenceDependencies = new(() =>
    {
        var assembly = typeof(Landing12GraphicsShaderBundleTests).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + ".reference-shader-dependencies.json");
        Assert.NotNull(stream);
        var report = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream);
        Assert.NotNull(report);
        return report;
    });

    [Fact]
    public void TheGraphicsFixtureBundleContainsEveryDrawAndReferenceVariant()
    {
        const string family = "landing12Graphics.";
        var bundle = GpuShaderBundle.FromAssembly(typeof(Landing12GraphicsShaderBundleTests).Assembly);
        (string Id, string Variant)[] expected =
        [
            ("depth-clip", ""),
            ("device-smoke", ""),
            ("material-mip-bias", "ground-band"),
            ("material-mip-bias", "ground-field"),
            ("material-mip-bias", "ground-field-unbiased"),
            ("material-mip-bias", "model-band"),
            ("material-mip-bias", "model-field"),
            ("material-mip-bias", "model-field-unbiased"),
            ("outline-composite", ""),
            ("outline-rigid-full", ""),
            ("outline-rigid-visible", ""),
            ("outline-silhouette", ""),
            ("outline-silhouette", "visibility3"),
            ("outline-silhouette-motion", ""),
            ("outline-silhouette-motion", "visibility4"),
            ("outline-skinned-full", ""),
            ("outline-skinned-visible", ""),
            ("rigid-motion-storage", ""),
            ("sampler-explicit-lod", ""),
            ("sampler-wrap", ""),
            ("skinning", ""),
            ("skinning", "split-uniforms"),
            ("submission-tint", ""),
            ("vertex-storage", ""),
            ("water-optics-texture-sampler", ""),
        ];
        var found = bundle.Programs.Where(program => program.Id.StartsWith(family, StringComparison.Ordinal))
            .Select(program => (Id: program.Id[family.Length..], program.Variant))
            .OrderBy(program => program.Id, StringComparer.Ordinal)
            .ThenBy(program => program.Variant, StringComparer.Ordinal);

        Assert.Equal(expected, found);
        Assert.DoesNotContain(bundle.ComputePrograms, program => program.Id.StartsWith(family, StringComparison.Ordinal));
    }

    public static TheoryData<string, string[]> ReferenceModules => new()
    {
        { "landing12Graphics/outlineComposite.slang", [] },
        { "landing12Graphics/outlineMasks.slang", ["landing12Graphics/outlineReference.slang"] },
        { "landing12Graphics/outlineHull.slang", ["landing12Graphics/outlineReference.slang"] },
        { "landing12Graphics/outlineReference.slang", [] },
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
