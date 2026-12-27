using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

/// <summary>A workload commit and its authorization commit, made once with git and kept in memory for every workflow fixture.</summary>
internal sealed class RendererPerfWorkflowRepository
{
    internal const string ManifestPath = "tools/Renderer.Perf.Tests/authorized/pilot-linux.json";
    static readonly Lazy<RendererPerfWorkflowRepository> Ordinary = new(() => new(hostileAdmission: false));
    static readonly Lazy<RendererPerfWorkflowRepository> Hostile = new(() => new(hostileAdmission: true));
    readonly (string Path, byte[] Content)[] _files;
    internal readonly string Workload;
    internal readonly string Authorization;

    internal static RendererPerfWorkflowRepository Get(bool hostileAdmission) => (hostileAdmission ? Hostile : Ordinary).Value;

    internal RendererPerfWorkflowRepository(bool hostileAdmission)
    {
        string root = Directory.CreateTempSubdirectory("khaozengine-renderer-perf-repository-").FullName;
        try
        {
            string Git(params string[] arguments)
            {
                var start = new ProcessStartInfo("git", ["-C", root, .. arguments]);
                // The user's settings and an outer hook's variables would otherwise reach the files kept below.
                foreach (string variable in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(variable);
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = start.Environment["XDG_CONFIG_HOME"] = Path.Combine(root, "no-config");
                return RendererPerfHostProcess.Run(start);
            }
            void Add(string path, string text)
            {
                string file = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
                Git("add", "--", path);
            }

            Git("init", "--quiet", "--template=");
            Git("config", "user.name", "Contract test");
            Git("config", "user.email", "contract@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", "no-hooks");
            // Kept in the copies too, where git runs with the user's settings and would start a monitor for each one.
            Git("config", "core.fsmonitor", "false");
            Add("workload.txt", "synthetic workload, never executed");
            if (hostileAdmission)
            {
                Add("scripts/renderer-perf-workflow.ps1", """
                    param([string]$Mode)
                    if ($Mode -eq 'Select') {
                        'matrix={"include":[{"leg":"linux-vulkan","runner":"self-hosted","backend":"vulkan-native","jobMinutes":999},{"leg":"linux-vulkan","runner":"self-hosted","backend":"vulkan-native","jobMinutes":999}]}'
                    }
                    exit 0
                    """);
                Add(".github/workflows/gpu-hosted-bench.yml", "attacker-controlled selector");
            }
            Git("commit", "--quiet", "-m", "test(renderer-perf): synthetic workload");
            Workload = Git("rev-parse", "HEAD");
            var manifest = RendererPerfProtocolTests.ManifestJson();
            manifest["workloadSha"] = Workload;
            Add(ManifestPath, manifest.ToJsonString());
            Git("commit", "--quiet", "-m", "test(renderer-perf): synthetic authorization");
            Authorization = Git("rev-parse", "HEAD");
            _files = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => (Path.GetRelativePath(root, file), File.ReadAllBytes(file)))];
        }
        finally
        {
            RendererPerfFixtureDirectory.Delete(root);
        }
    }

    internal void WriteTo(string directory)
    {
        foreach (var (path, content) in _files)
        {
            string file = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, content);
        }
    }
}
