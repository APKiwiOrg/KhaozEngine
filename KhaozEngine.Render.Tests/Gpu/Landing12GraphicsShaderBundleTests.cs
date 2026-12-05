using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class Landing12GraphicsShaderBundleTests
{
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
        { "landing12Graphics/outlineMasks.slang", ["landing12Graphics.outlineReference"] },
        { "landing12Graphics/outlineHull.slang", ["landing12Graphics.outlineReference"] },
        { "landing12Graphics/outlineReference.slang", [] },
    };

    [Theory, MemberData(nameof(ReferenceModules))]
    public void ReferenceShadersUseOnlyTheirAllowedDependencies(string file, string[] allowedModules)
    {
        string path = Path.Combine(SourceSweep.RepositoryRoot(), "KhaozEngine.Render.Tests", "Gpu", "Shaders", file);
        string source = SourceSweep.WithoutComments(File.ReadAllText(path));
        foreach (Match dependency in Regex.Matches(source, @"\bimport\s+(?<module>[^;]+);|#\s*include\s*(?<module>[^\r\n]+)"))
        {
            string module = dependency.Groups["module"].Value.Trim();
            Assert.True(allowedModules.Contains(module, StringComparer.Ordinal), $"{file} imports {module}.");
        }
    }
}
