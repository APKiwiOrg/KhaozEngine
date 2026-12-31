using KhaozEngine.Gpu;
using KhaozEngine.Tests.Render3D;
using System.Diagnostics;
using System.Globalization;

internal sealed record ProbeCase(string Name, CanvasBatchSurface Surface, Action Draw, int Passes);

internal sealed class Timing(IGpuDevice device, string path)
{
    internal void Run(IReadOnlyList<ProbeCase> cases, int rounds, int warm = 5)
    {
        using var pool = device.Factory.CreateTimestampPool(2);
        using var writer = File.CreateText(path);
        writer.WriteLine("case,round,position,passes,submit_gpu_us,record_cpu_us");
        Console.WriteLine($"{device.Capabilities.DeviceName} {Stopwatch.GetTimestamp()}");
        ulong[] ticks = new ulong[2];
        for (int round = -warm; round < rounds; round++)
        {
            for (int i = 0; i < cases.Count; i++)
            {
                int index = round < 0 ? i : (round / 2 + (round % 2 == 0 ? i : cases.Count - 1 - i)) % cases.Count;
                var test = cases[index];
                var commands = test.Surface.Commands;
                double record;
                using (GpuRecording.Open(device, commands, "Offscreen timing"))
                {
                    commands.BeginTimestamps(pool, 2);
                    commands.WriteTimestamp(pool, 0);
                    long first = Stopwatch.GetTimestamp();
                    for (int pass = 0; pass < test.Passes; pass++)
                    {
                        test.Surface.BeginFrame();
                        test.Draw();
                        // Binding a distinct framebuffer forces an otherwise empty clear to execute.
                        commands.SetFramebuffer(test.Surface.Boundary);
                    }
                    record = Stopwatch.GetElapsedTime(first).TotalMicroseconds;
                    ((IGpuCommandListTimestampEnd)commands).FinishTimestampsOnEnd(pool, 1);
                }
                using var fence = device.Factory.CreateFence();
                device.Submit(commands, fence);
                device.WaitForIdle();
                if (pool.TryResolve(fence, ticks, out double period) != GpuTimestampStatus.Ready)
                    throw new InvalidOperationException("GPU timestamps did not resolve.");
                double micros = (ticks[1] - ticks[0]) * period / 1000;
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{test.Name},{round},{i},{test.Passes},{micros:F3},{record:F3}"));
            }
            writer.Flush();
        }
    }
}
