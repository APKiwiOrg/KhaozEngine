using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed partial class BundleBuildTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ModuleDependenciesFollowTheDefinesOfAnAliasedManifestSource(bool compute, bool fragmentTarget)
    {
        var family = Path.Combine(_folder, "reference");
        Directory.CreateDirectory(family);
        var manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(manifest, """{"include":["reference/programs.json"]}""");
        string stages = compute ? """ "compute":"computeMain" """
            : """ "vertex":"vertexMain","fragment":"fragmentMain" """;
        string defines = fragmentTarget
            ? """ "defines":{"VARIANT":"1"},"fragmentTargetDefines":{"metal":{"READ_DEPENDENCY":"1"}} """
            : """ "defines":{"VARIANT":"1","READ_DEPENDENCY":"1"} """;
        File.WriteAllText(Path.Combine(family, "programs.json"), $$"""
            {"programs":[{"id":"reference.probe","source":"./probe.slang",{{stages}},
              "variants":[{"name":""},{"name":"with-dependency",{{defines}}}]}]}
            """);
        File.WriteAllText(Path.Combine(family, "probe.slang"), """
            #if defined(VARIANT) && defined(READ_DEPENDENCY)
            #include "dependency.slang"
            #endif
            [shader("vertex")] float4 vertexMain() : SV_Position { return 0; }
            [shader("fragment")] float4 fragmentMain() : SV_Target0 { return 0; }
            [shader("compute")] [numthreads(1, 1, 1)] void computeMain() {}
            """);
        File.WriteAllText(Path.Combine(family, "dependency.slang"), "static const float value = 1.0;\n");
        var modules = Path.Combine(_folder, "modules.txt");
        var report = Path.Combine(_folder, "dependencies.json");
        File.WriteAllLines(modules, ["reference/probe.slang"]);

        SlangModuleDependencies.Write(manifest, modules, PinnedSlangc.Value, report);

        var dependencies = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllBytes(report));
        Assert.NotNull(dependencies);
        Assert.Equal(new[] { "reference/dependency.slang" }, dependencies["reference/probe.slang"]);
    }

    [Fact]
    public void StagedManifestRejectsAnUnmatchedProgramSource()
    {
        var input = Path.Combine(_folder, "input");
        Directory.CreateDirectory(input);
        var stagedSources = new StagedSlangSources(input, Path.Combine(_folder, "work"));
        var manifest = new ShaderManifest([
            new ManifestProgram("reference.probe", "missing.slang", new ManifestComputeStage("computeMain", false),
                [new ManifestVariant("", new Dictionary<string, string>())]),
        ]);

        var refusal = Assert.Throws<ShaderBuildException>(() => stagedSources.ResolveProgramSources(manifest));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("reference.probe", refusal.ProgramId);
        Assert.Equal("missing.slang", refusal.Parameter);
    }
}
