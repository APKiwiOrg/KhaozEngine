using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

/// <summary>Runs a fixture's child processes so that no two pwsh processes share a startup profile at the same time.</summary>
internal sealed class RendererPerfPowerShellCache : IDisposable
{
    static readonly Lock SharedCache = new();
    string? _directory;

    internal (int Code, string Output) Run(ProcessStartInfo start)
    {
        // PowerShell takes this folder from the Windows known folders and has no setting for it, so the children take turns there.
        if (OperatingSystem.IsWindows())
            lock (SharedCache) return Finish(start);
        // pwsh rewrites its multicore JIT startup profile on exit, so parallel fixtures need separate caches.
        // https://github.com/APKiwiOrg/KhaozEngine/issues/1642
        _directory ??= Directory.CreateTempSubdirectory("khaozengine-renderer-perf-pwsh-").FullName;
        start.Environment["XDG_CACHE_HOME"] = _directory;
        return Finish(start);
    }

    static (int Code, string Output) Finish(ProcessStartInfo start)
    {
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        // These finite headless commands complete independently of the machine's current load.
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    public void Dispose()
    {
        if (_directory is not null && Directory.Exists(_directory)) RendererPerfFixtureDirectory.Delete(_directory);
    }
}
