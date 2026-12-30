using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>Builds one placement probe and holds its refusal.</summary>
public abstract class ShaderResourcePlacementCase : IDisposable
{
    protected readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-resource-placement-tests", Guid.NewGuid().ToString("N"));

    protected void AssertRefusal(string stage, string source, ShaderBuildFailure reason, string parameter, string? entryPoint = null)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "probe.slang"), source);
        string stages = stage == "compute" ? "\"compute\": \"computeMain\"" :
            "\"vertex\": \"vertexMain\", \"fragment\": \"fragmentMain\"";
        var manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(manifest, $$"""
            { "programs": [{ "id": "placement-probe", "source": "probe.slang", {{stages}} }] }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderBundleBuilder.Build(
            manifest, BundleBuildCase.PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null));

        Assert.Equal((reason, "placement-probe", parameter, entryPoint),
            (refusal.Failure, refusal.ProgramId, refusal.Parameter, refusal.EntryPoint));
    }

    protected static string EntryPointSource(string stage, string declaration, string read) => stage switch
    {
        "compute" => $$"""
            [[vk::binding(0, 0)]] [[vk::image_format("r32ui")]] WTexture2D<uint> Result;
            [shader("compute")]
            [numthreads(1, 1, 1)]
            void computeMain(uint3 id : SV_DispatchThreadID, {{declaration}}) { Result.Store(id.xy, {{read}}); }
            """,
        "vertex" => $$"""
            [shader("vertex")]
            float4 vertexMain(float2 p : TEXCOORD0, {{declaration}}) : SV_Position { return float4(p, 0, 1) + float({{read}}); }
            [shader("fragment")]
            float fragmentMain() : SV_Depth { return 0; }
            """,
        "fragment" => $$"""
            [shader("vertex")]
            float4 vertexMain(float2 p : TEXCOORD0) : SV_Position { return float4(p, 0, 1); }
            [shader("fragment")]
            float fragmentMain({{declaration}}) : SV_Depth { return float({{read}}); }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
