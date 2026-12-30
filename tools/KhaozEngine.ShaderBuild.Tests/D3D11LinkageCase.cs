using System;
using System.IO;
using KhaozEngine.ShaderBuild;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>Builds one linkage program in a folder of the test's own.</summary>
public abstract class D3D11LinkageCase : IDisposable
{
    protected readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-linkage-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    protected byte[] BuildSource(string source)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "linkage.slang"), source);
        var manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(
            manifest,
            """{ "programs": [ { "id": "linkage", "source": "linkage.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ] }""");
        return ShaderBundleBuilder.Build(
            manifest, BundleBuildCase.PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null);
    }
}
