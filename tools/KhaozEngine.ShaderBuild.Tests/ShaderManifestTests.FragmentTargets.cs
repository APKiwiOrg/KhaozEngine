using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed partial class ShaderManifestTests
{
    [Fact]
    public void Target_and_define_keys_are_ordinal_and_can_repeat_between_targets()
    {
        var path = Write("""
            {"programs":[{"id":"precision","source":"sprite.slang","vertex":"v","fragment":"f",
              "variants":[{"name":""},{"name":"local","fragmentTargetDefines":{
                "spirv":{"A":"1"}, "metal":{"z":"2","a":"3","A":"4"}, "hlsl":{"A":"5"}
              }}]}]}
            """);

        var variants = Assert.Single(ShaderManifest.Load(path).Programs).Variants;
        Assert.Empty(variants[0].FragmentTargetDefines);
        var targets = variants[1].FragmentTargetDefines;
        Assert.Equal(["hlsl", "metal", "spirv"], targets.Keys);
        Assert.Equal(["A", "a", "z"], targets["metal"].Keys);
        Assert.Equal("4", targets["metal"]["A"]);
        Assert.Equal("1", targets["spirv"]["A"]);
    }

    [Theory]
    [InlineData(""" "fragmentTargetDefines": {"Metal":{}} """, "Metal")]
    [InlineData(""" "fragmentTargetDefines": {"metal":{},"metal":{}} """, "metal")]
    [InlineData(""" "fragmentTargetDefines": {"metal":{"MODE":"1","MODE":"2"}} """, "MODE")]
    [InlineData(""" "fragmentTargetDefines": {"metal":{"MODE":1}} """, "MODE")]
    [InlineData(""" "fragmentTargetDefines": {"metal":{"BAD-NAME":"1"}} """, "BAD-NAME")]
    [InlineData(""" "fragmentTargetDefines": {"metal":{"MODE":"1"}}, "defines": {"MODE":"1"} """, "MODE")]
    [InlineData(""" "fragmentTargetDefines": {}, "fragmentTargetDefines": {} """, "fragmentTargetDefines")]
    [InlineData(""" "fragmentTargetDefines": [] """, "fragmentTargetDefines")]
    [InlineData(""" "fragmentTargetDefines": {"metal":null} """, "metal")]
    public void An_invalid_fragment_target_map_names_the_program_and_offending_key(string fields, string key)
    {
        var root = Write("""{"include":["a/programs.json"]}""");
        WriteFamily("""
            {"programs":[{"id":"a.precision","source":"one.slang","vertex":"v","fragment":"f",
              "variants":[{"name":"local","fragmentTargetDefines":{"metal":{"MODE":"1"}}}]}]}
            """);
        Assert.Equal("a/one.slang", Assert.Single(ShaderManifest.Load(root).Programs).Source);

        WriteFamily($$"""
            {"programs":[{"id":"a.precision","source":"one.slang","vertex":"v","fragment":"f",
              "variants":[{"name":"local",{{fields}}}]}]}
            """);
        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(root));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("a.precision", refusal.ProgramId);
        Assert.Equal(key, refusal.Parameter);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"spirv":{"MODE":"1"}}""")]
    public void A_typed_compute_variant_refuses_even_an_empty_target_map(string map)
    {
        const string program = """ "id":"kernel","source":"sprite.slang","compute":"computeMain" """;
        var control = Write($$"""{"programs":[{ {{program}}, "variants":[{"name":"local"}] }]}""");
        Assert.IsType<ManifestComputeStage>(Assert.Single(ShaderManifest.Load(control).Programs).Stages);

        var path = Write($$"""
            {"programs":[{ {{program}}, "variants":[{"name":"local","fragmentTargetDefines":{{map}}}] }]}
            """);
        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderManifest.Load(path));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("kernel", refusal.ProgramId);
        Assert.Equal("fragmentTargetDefines", refusal.Parameter);
    }
}
