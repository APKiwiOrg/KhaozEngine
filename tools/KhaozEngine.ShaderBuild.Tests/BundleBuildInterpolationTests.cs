using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class BundleBuildInterpolationTests : BundleBuildCase
{
    [Theory]
    [InlineData("FLAT_INPUT")]
    [InlineData("CENTROID_INPUT")]
    [InlineData("SAMPLE_INPUT")]
    [InlineData("INTEGER_SCALAR_INPUT")]
    [InlineData("INTEGER_INPUT")]
    [InlineData("INTEGER_ARRAY_INPUT")]
    public void Equivalent_emitted_input_interpolation_allows_target_defines(string macro)
    {
        var folder = CopyFragmentTargetFixture(Path.Combine(_folder, "interpolation"));
        var path = Path.Combine(folder, "programs.json");
        var metalDefine = macro is "INTEGER_SCALAR_INPUT" or "INTEGER_ARRAY_INPUT" ? "INTERPOLATION_PROBE" : "USE_HALF";
        File.WriteAllText(path, $$"""
            {"programs":[{"id":"interpolation","source":"precision.slang","vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"","defines":{"SHARED_GAIN":"3.0","{{macro}}":"1"},
                "fragmentTargetDefines":{"metal":{"{{metalDefine}}":"1"} } }]}]}
            """);

        Assert.NotEmpty(CompileTargetFixture(path));
    }

    private static byte[] CompileTargetFixture(string manifest) =>
        ShaderBundleBuilder.Build(manifest, PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null);
}
