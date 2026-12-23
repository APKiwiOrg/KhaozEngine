using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed class RendererPerfWorkflowText(string text)
{
    readonly string _text = text.ReplaceLineEndings("\n");

    internal string Job(string name) =>
        Regex.Match(_text.Split("\njobs:\n", 2)[1], $@"(?<=^  {Regex.Escape(name)}:\n).*?(?=^  [\w-]+:\n|\z)",
            RegexOptions.Multiline | RegexOptions.Singleline).Value;

    internal static string Selector([CallerFilePath] string source = "")
    {
        string repo = RendererPerfRepositoryPaths.Root;
        return File.ReadAllText(Path.Combine(repo, "scripts/renderer-perf-workflow.ps1")).ReplaceLineEndings("\n");
    }

    internal static RendererPerfWorkflowText Read([CallerFilePath] string source = "")
    {
        string repo = RendererPerfRepositoryPaths.Root;
        return new(File.ReadAllText(Path.Combine(repo, ".github/workflows/gpu-hosted-bench.yml")));
    }
}
