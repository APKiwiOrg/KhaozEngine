using System;
using System.Diagnostics;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfHostProcess
{
    const int HangTimeoutSeconds = 120;

    internal static string Run(string command, params string[] arguments)
        => Run(new ProcessStartInfo(command, arguments));

    internal static string Run(ProcessStartInfo start)
    {
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start " + start.FileName);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(HangTimeoutSeconds * 1000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Cold host inspection exceeded its {HangTimeoutSeconds}-second hang limit.");
        }
        string stdout = output.GetAwaiter().GetResult(), stderr = error.GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new InvalidOperationException(start.FileName + " failed. " + stderr);
        return stdout.TrimEnd();
    }
}
