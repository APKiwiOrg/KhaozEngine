using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed class RendererPerfWorkflowText(string text)
{
    readonly string _text = text.ReplaceLineEndings("\n");

    internal string Job(string name)
    {
        string jobs = Regex.Split(_text, "^jobs:\n", RegexOptions.Multiline)[1];
        Match job = Regex.Match(jobs, $@"(?<=^  {Regex.Escape(name)}:\n).*?(?=^\n?  [\w-]+:\n|\z)",
            RegexOptions.Multiline | RegexOptions.Singleline);
        return job.Success ? job.Value : throw new ArgumentException($"The workflow has no job {name}", nameof(name));
    }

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
