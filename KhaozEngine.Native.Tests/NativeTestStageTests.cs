using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace KhaozEngine.Tests.Native;

[Trait("Category", "Native")]
public sealed class NativeTestStageTests
{
    [Fact]
    public void A_folder_that_cannot_go_does_not_keep_the_others()
    {
        var stage = new NativeTestStage();
        string first = stage.For(null);
        string second = stage.For(typeof(NativeTestStageTests).Assembly.Location);
        Assert.NotEqual(first, second);
        NativeTestStage.Delete(first);

        var failure = Assert.Throws<AggregateException>(stage.Dispose);

        Assert.IsType<DirectoryNotFoundException>(Assert.Single(failure.InnerExceptions));
        foreach (string folder in new[] { first, second })
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), Path.GetFileName(folder) + "*"));
    }

    [Fact]
    public async Task A_new_host_removes_the_folder_of_a_dead_host_and_keeps_that_of_a_running_one()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        string temp = Directory.CreateTempSubdirectory("ke-stage-hosts-").FullName;
        var hosts = new List<Process>();
        try
        {
            Process running = StartHost(), killed = StartHost();
            string kept = await Folder(running), abandoned = await Folder(killed);
            killed.Kill();
            await killed.WaitForExitAsync(timeout.Token);
            Assert.True(Directory.Exists(abandoned));

            Process next = StartHost();
            string own = await Folder(next);

            Assert.False(Directory.Exists(abandoned));
            Assert.True(Directory.Exists(kept));
            Assert.True(Directory.Exists(own));

            await End(running);
            await End(next);
            // A killed runtime also leaves its debugger pipes here.
            Assert.Empty(Directory.EnumerateFileSystemEntries(temp, "ke-native-test-*"));
        }
        finally
        {
            foreach (Process host in hosts)
            {
                using (host)
                {
                    if (!host.HasExited) host.Kill();
                    await host.WaitForExitAsync();
                }
            }
            NativeTestStage.Delete(temp);
        }

        Process StartHost()
        {
            Process host = Start(temp);
            hosts.Add(host);
            return host;
        }

        async Task<string> Folder(Process host) =>
            await host.StandardOutput.ReadLineAsync(timeout.Token)
            ?? throw new InvalidOperationException(await host.StandardError.ReadToEndAsync(timeout.Token));

        async Task End(Process host)
        {
            host.StandardInput.Close();
            await host.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, host.ExitCode);
        }
    }

    [Fact]
    public async Task A_new_host_removes_an_owner_file_without_a_folder_unless_its_host_runs()
    {
        string temp = Directory.CreateTempSubdirectory("ke-stage-hosts-").FullName;
        string dead = Path.Combine(temp, "ke-native-test-dead.owner"), starting = Path.Combine(temp, "ke-native-test-starting.owner");
        try
        {
            await File.WriteAllTextAsync(dead, "");
            using (new FileStream(starting, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using Process host = Start(temp);
                host.StandardInput.Close();
                string? folder = await host.StandardOutput.ReadLineAsync();
                await host.WaitForExitAsync();

                Assert.True(host.ExitCode == 0, await host.StandardError.ReadToEndAsync());
                Assert.NotNull(folder);
                Assert.Equal([starting], Directory.EnumerateFileSystemEntries(temp, "ke-native-test-*"));
            }
        }
        finally
        {
            NativeTestStage.Delete(temp);
        }
    }

    static Process Start(string temp)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [typeof(NativeTestStageTests).Assembly.Location, "stage-host"])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string variable in new[] { "TMPDIR", "TMP", "TEMP" }) start.Environment[variable] = temp;
        return Process.Start(start) ?? throw new InvalidOperationException("The stage host did not start.");
    }

    internal static void Host()
    {
        using var stage = new NativeTestStage();
        Console.WriteLine(stage.For(null));
        Console.In.ReadLine();
    }
}
