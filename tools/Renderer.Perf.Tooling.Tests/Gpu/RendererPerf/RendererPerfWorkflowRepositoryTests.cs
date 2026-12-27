using System;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

[Collection("NativeDeviceLifecycle")]
public sealed class RendererPerfWorkflowRepositoryTests
{
    [Theory]
    [InlineData("core", "fsmonitor", "true")]
    [InlineData("core", "excludesFile", "ignore-all")]
    [InlineData("init", "defaultObjectFormat", "sha256")]
    public void Template_is_made_without_the_users_git_settings(string section, string key, string value)
    {
        const string Variable = "GIT_CONFIG_GLOBAL";
        string root = Directory.CreateTempSubdirectory("khaozengine-renderer-perf-git-settings-").FullName;
        string settings = Path.Combine(root, "settings"), checkout = Path.Combine(root, "checkout");
        string? previous = Environment.GetEnvironmentVariable(Variable);
        try
        {
            File.WriteAllText(Path.Combine(root, "ignore-all"), "*\n");
            if (key == "excludesFile") value = Path.Combine(root, value).Replace('\\', '/');
            File.WriteAllText(settings, $"[{section}]\n{key} = {value}\n");
            Environment.SetEnvironmentVariable(Variable, settings);

            var repository = new RendererPerfWorkflowRepository(hostileAdmission: false);
            repository.WriteTo(checkout);

            string Git(params string[] arguments) => RendererPerfHostProcess.Run("git", ["-C", checkout, .. arguments]);
            Assert.Equal(value, Git("config", "--global", $"{section}.{key}"));
            Assert.Equal("false", Git("config", "core.fsmonitor"));
            Assert.Equal(40, repository.Workload.Length);
            Assert.Equal(repository.Authorization, Git("rev-parse", "HEAD"));
            Assert.Empty(Git("status", "--porcelain"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, previous);
            RendererPerfFixtureDirectory.Delete(root);
        }
    }
}
