using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace KhaozEngine.WaterProbe;

/// <summary>One question in a process of its own, because Mesa reads its settings once.</summary>
internal sealed record ProbeProcess(int? ExitCode, string Log, TimeSpan Time)
{
    internal static ProbeProcess Run(string program, IEnumerable<string> arguments, string logPath, TimeSpan limit,
        IReadOnlyDictionary<string, string?> settings, string? folder = null)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = folder ?? Environment.CurrentDirectory
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        foreach ((string name, string? value) in settings) start.Environment[name] = value;

        var clock = Stopwatch.StartNew();
        using var writer = new StreamWriter(logPath);
        var gate = new Lock();
        void Keep(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null) return;
            lock (gate) writer.WriteLine(line.Data);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        process.OutputDataReceived += Keep;
        process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        bool ended = process.WaitForExit(limit);
        if (!ended) process.Kill(entireProcessTree: true);
        process.WaitForExit();
        lock (gate) writer.Flush();
        writer.Close();
        return new(ended ? process.ExitCode : null, File.ReadAllText(logPath), clock.Elapsed);
    }

    internal string Ending => ExitCode is { } code ? $"exit code {code}" : "stopped at its time limit";
}
