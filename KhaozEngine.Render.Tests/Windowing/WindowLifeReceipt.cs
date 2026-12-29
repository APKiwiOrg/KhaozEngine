using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

internal sealed record WindowLifePresent(string Name, ulong Presents);

internal sealed record WindowLifeReceipt(string Backend, string Adapter, string DriverVersion, WindowLifePresent[] Steps)
{
    const string Prefix = "KE_WINDOW_LIFE ";
    static readonly string[] ExpectedSteps =
        ["show", "resize", "borderless", "windowed after borderless", "exclusive", "windowed after exclusive", "minimize", "restore"];

    internal static void Write(string backend, string adapter, string driverVersion, List<WindowLifePresent> steps)
        => Console.WriteLine(Prefix + JsonSerializer.Serialize(new WindowLifeReceipt(backend, adapter, driverVersion, [.. steps])));

    internal static (string Line, string Adapter) Read(string output, string backend)
    {
        string line = Assert.Single(output.Split('\n', StringSplitOptions.TrimEntries),
            candidate => candidate.StartsWith(Prefix, StringComparison.Ordinal));
        var receipt = JsonSerializer.Deserialize<WindowLifeReceipt>(line[Prefix.Length..]);
        Assert.NotNull(receipt);
        Assert.Equal(backend, receipt.Backend);
        Assert.False(string.IsNullOrWhiteSpace(receipt.Adapter));
        Assert.False(string.IsNullOrWhiteSpace(receipt.DriverVersion));
        Assert.NotNull(receipt.Steps);
        Assert.Equal(ExpectedSteps, receipt.Steps.Select(step => step.Name));
        foreach (var step in receipt.Steps)
            Assert.Equal(step.Name != "minimize", step.Presents > 0);
        if (backend == "vulkan-native")
        {
            using var pin = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "windows-vulkan-leg-driver.json")));
            Assert.Equal(pin.RootElement.GetProperty("driver_version").GetUInt32().ToString(CultureInfo.InvariantCulture),
                receipt.DriverVersion);
            Assert.Contains("llvmpipe", receipt.Adapter, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(pin.RootElement.GetProperty("compiler").GetString()!, receipt.Adapter, StringComparison.Ordinal);
        }
        return (line, receipt.Adapter);
    }
}

public sealed partial class AppWindowDisposalTests
{
    void VerifyWindowLifeReceipt(string childOutput, string backend)
    {
        var (line, adapter) = WindowLifeReceipt.Read(childOutput, backend);
        string label = backend == "vulkan-native" ? "Vulkan" : "Direct3D 11";
        output.WriteLine($"{label} adapter: {adapter}");
        output.WriteLine(line);
    }
}
