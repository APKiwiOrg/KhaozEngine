using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ComputeWorkgroupReflectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("missing")]
    [InlineData("zero")]
    [InlineData("wrong arity")]
    [InlineData("out of range")]
    [InlineData("nonliteral")]
    [InlineData("wrong name")]
    [InlineData("wrong stage")]
    [InlineData("duplicate entry")]
    [InlineData("duplicate size")]
    [InlineData("duplicate name")]
    [InlineData("duplicate stage")]
    [InlineData("duplicate entry list")]
    [InlineData("Metal disagrees")]
    [InlineData("HLSL disagrees")]
    public void The_compute_group_must_be_literal_positive_and_agree_across_targets(string? defect)
    {
        const string entry = """{"name":"computeMain","stage":"compute","threadGroupSize":[8,4,2]}""";
        const string valid = $$"""{"entryPoints":[{{entry}}]}""";
        var changed = defect switch
        {
            "missing" => valid.Replace(""","threadGroupSize":[8,4,2]""", ""),
            "zero" => valid.Replace("[8,4,2]", "[8,0,2]"),
            "wrong arity" => valid.Replace("[8,4,2]", "[8,4]"),
            "out of range" => valid.Replace("[8,4,2]", "[4294967296,4,2]"),
            "nonliteral" => valid.Replace("[8,4,2]", """["8",4,2]"""),
            "wrong name" => valid.Replace("computeMain", "other"),
            "wrong stage" => valid.Replace("compute\"", "vertex\""),
            "duplicate entry" => $$"""{"entryPoints":[{{entry}},{{entry}}]}""",
            "duplicate size" => valid.Replace("\"threadGroupSize\":", "\"threadGroupSize\":[16,1,1],\"threadGroupSize\":"),
            "duplicate name" => valid.Replace("\"name\":", "\"name\":\"other\",\"name\":"),
            "duplicate stage" => valid.Replace("\"stage\":", "\"stage\":\"vertex\",\"stage\":"),
            "duplicate entry list" => valid.Replace("\"entryPoints\":", "\"entryPoints\":[],\"entryPoints\":"),
            "Metal disagrees" or "HLSL disagrees" => valid.Replace("[8,4,2]", "[8,4,1]"),
            _ => valid,
        };
        var metal = defect == "HLSL disagrees" ? valid : changed;
        var hlsl = defect == "HLSL disagrees" ? changed : valid;

        if (defect is null)
        {
            Assert.Equal((8u, 4u, 2u), ComputeWorkgroupReflection.RequireAgreement("computeMain", valid, metal, hlsl));
            return;
        }

        var refusal = Assert.Throws<ShaderBuildException>(
            () => ComputeWorkgroupReflection.RequireAgreement("computeMain", valid, metal, hlsl));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("computeMain", refusal.EntryPoint);
    }
}
