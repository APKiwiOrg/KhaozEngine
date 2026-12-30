using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Game;
using Xunit;
using static KhaozEngine.Tests.Game.StartupFailureProcess;

namespace KhaozEngine.Tests.Game;

/// <summary>What a game that can't open its window or device leaves behind, from the crash file to the exit code of its process.</summary>
[Trait("MacLanding", "KhaozEngine.Game")]
public sealed class StartupFailureProcessTests
{
    static readonly Lazy<Task<Ending>> Crash = new(() => Play("unrelated"));

    [Theory]
    [InlineData("refused", GameHandler, Shown)]
    [InlineData("default-window", GameHandler, Shown)]
    [InlineData("rethrown", GameCatch, GameHandler, Shown)]
    [InlineData("wrapped", GameHandler, Shown)]
    [InlineData("reported-twice", Shown, GameHandler)]
    [InlineData("crash-file-armed-last", GameHandler, Shown)]
    [InlineData("single-instance", GameHandler, InstanceHeld, InstanceFree, Shown)]
    [InlineData("single-instance-twice", GameHandler, InstanceHeld, InstanceFree, Shown)]
    [InlineData("show-fails", GameHandler, Problem)]
    [InlineData("suppressed", GameHandler)]
    [InlineData("real-surroundings", GameHandler)]
    [InlineData("handled-then-unrelated", GameHandler)]
    [InlineData("after-the-window", GameHandler)]
    [InlineData("unrelated", GameHandler)]
    public async Task A_game_that_dies_leaves_one_crash_file_and_tells_only_of_a_failed_start(string scenario, params string[] expected)
    {
        Ending ending = await Play(scenario);

        Assert.Equal((await Crash.Value).ExitCode, ending.ExitCode);
        string crashFile = Assert.Single(ending.CrashFiles);
        Assert.Equal(expected.Select(line => line == Shown ? $"{Shown}|{Title}|{crashFile}" : line), ending.Report);
    }

    [Fact]
    public async Task A_game_without_a_crash_file_still_tells_the_player()
    {
        Ending ending = await Play("without-crash-file");

        Assert.Equal((await Crash.Value).ExitCode, ending.ExitCode);
        Assert.Empty(ending.CrashFiles);
        Assert.Equal([GameHandler, $"{Shown}|{Title}|"], ending.Report);
    }

    [Fact]
    public async Task A_game_uses_its_own_catalog_with_the_keys_of_its_system()
        => Assert.Equal([GameHandler, OperatingSystem.IsLinux() ? "startup.failure.driverLacksFeatureOnLinux" : "startup.failure.driverLacksFeature"],
            (await Play("catalog")).Report);

    [Fact]
    public async Task A_game_that_handles_the_failure_shows_and_writes_nothing()
    {
        Ending ending = await Play("handled");

        Assert.Equal(0, ending.ExitCode);
        Assert.Empty(ending.CrashFiles);
        Assert.Empty(ending.Report);
    }

    [Theory]
    [InlineData(false, null, "KE_MAX_FRAMES", "0", "SDL_VIDEO_DRIVER", "Pipe", "Pipe")]
    [InlineData(true, "true", "KE_MAX_FRAMES", "5", "SDL_VIDEODRIVER", "File", "Device")]
    [InlineData(false, null, "KE_AUTOMATION", "1", "SDL_VIDEO_DRIVER", "Pipe", "Pipe")]
    public async Task The_surroundings_come_from_the_system(bool shell, string? ci, string runVariable, string run, string driverVariable,
        string output, string error)
    {
        Ending ending = await Play("surroundings", shell, new() { ["CI"] = ci, [runVariable] = run, [driverVariable] = "offscreen" });

        Assert.Equal(0, ending.ExitCode);
        Assert.Equal($"{nameof(StartupFailureSurroundings)} {{ Desktop = False, ContinuousIntegration = {ci is not null}, "
            + $"Unattended = {run != "0"}, Output = {output}, Error = {error} }}", Assert.Single(ending.Report));
    }

    sealed record Ending(int ExitCode, string[] CrashFiles, string[] Report);

    static async Task<Ending> Play(string scenario, bool shell = false, Dictionary<string, string?>? environment = null)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("ke-startup-failure-");
        try
        {
            string[] command = [Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                typeof(StartupFailureProcessTests).Assembly.Location, Command, scenario, folder.FullName];
            ProcessStartInfo start = shell ? InShell(command, Path.Combine(folder.FullName, "output.txt")) : new(command[0], command[1..]);
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            // The native host checks the size before it loads or opens anything, so no child ever has a window.
            start.Environment["KE_WINDOW_PROVIDER"] = "native";
            start.Environment["DISPLAY"] = ":0";
            foreach (string variable in new[] { "CI", "KE_MAX_FRAMES", "KE_AUTOMATION", "SDL_VIDEO_DRIVER", "SDL_VIDEODRIVER" }) start.Environment.Remove(variable);
            foreach (var (name, value) in environment ?? []) start.Environment[name] = value;

            using Process game = Process.Start(start) ?? throw new InvalidOperationException("The game did not start.");
            using var hang = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try
            {
                Task output = game.StandardOutput.ReadToEndAsync(hang.Token), error = game.StandardError.ReadToEndAsync(hang.Token);
                await game.WaitForExitAsync(hang.Token);
                await Task.WhenAll(output, error);
            }
            catch (OperationCanceledException)
            {
                if (!game.HasExited) game.Kill(entireProcessTree: true);
                throw;
            }

            string crashes = Path.Combine(folder.FullName, "crash"), report = Path.Combine(folder.FullName, "report.txt");
            return new(game.ExitCode, Directory.Exists(crashes) ? Directory.GetFiles(crashes) : [],
                File.Exists(report) ? await File.ReadAllLinesAsync(report) : []);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static ProcessStartInfo InShell(string[] command, string output)
    {
        string quoted = string.Join(' ', command.Select(part => $"\"{part}\""));
        return OperatingSystem.IsWindows()
            ? new("cmd.exe") { Arguments = $"/s /c \"{quoted} > \"{output}\" 2>nul\"" }
            : new("/bin/sh", ["-c", $"{quoted} > \"{output}\" 2>/dev/null"]);
    }
}
