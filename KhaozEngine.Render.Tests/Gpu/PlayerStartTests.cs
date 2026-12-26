using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class PlayerStartTests
{
    static readonly StartupDeviceIdentity Adapter = new(GpuBackendKind.VulkanNative, "GPU", false, default, true, true, true, 8,
        16384, 8, 1u << 27, new(1, 1, 1, 1, 1), null,
        new("uuid:01", "VkPhysicalDeviceProperties.driverVersion=2479161344", new(0, 0, 4, "ab", 4206592, 4206592, 3, 0x1f, 2,
            StartupPresentCompletion.KhrFence)));

    [Theory]
    [InlineData("stock", null, null)]
    [InlineData("stock", "", PlayerRefusal.WindowVariableSet)]
    [InlineData("stock", "silk", PlayerRefusal.WindowVariableSet)]
    [InlineData("silk", "silk", null)]
    [InlineData("silk", null, PlayerRefusal.WindowVariableMismatch)]
    [InlineData("silk", "native", PlayerRefusal.WindowVariableMismatch)]
    [InlineData("sdl", "native", null)]
    [InlineData("sdl", "sdl", PlayerRefusal.WindowVariableMismatch)]
    public void ARunStartsOnlyWithTheWindowVariableOfItsHost(string host, string? value, PlayerRefusal? expected)
    {
        var variables = Read(("KE_WINDOW_PROVIDER", value));

        var refusal = Record.Exception(() => PlayerStart.RequireWindowVariable(host, variables)) as PlayerException;

        Assert.Equal(expected, refusal?.Reason);
        if (refusal is not null) Assert.Contains("KE_WINDOW_PROVIDER", PlayerAdvice.For(refusal));
    }

    [Fact]
    public void AHardwareRunRefusesEveryEngineVariableAndRecordsVulkanOnes()
    {
        var clean = Read(("VK_SDK_PATH", "sdk"), ("PATH", "other"), ("KHAOZ_OTHER", "other"));
        PlayerStart.RequireNoEngineVariables("stock", clean);
        Assert.Equal(new SortedDictionary<string, string> { ["VK_SDK_PATH"] = "sdk" }, clean);

        var variables = Read(("ke_renderer", "native"), ("KE_GRAPHICS_BACKEND", ""), ("KE_WINDOW_PROVIDER", "native"), ("VK_SDK_PATH", "sdk"));
        foreach (var (host, names) in new (string, string[])[]
        {
            ("stock", ["KE_GRAPHICS_BACKEND", "KE_RENDERER", "KE_WINDOW_PROVIDER"]),
            ("sdl", ["KE_GRAPHICS_BACKEND", "KE_RENDERER"]),
        })
        {
            var refusal = Assert.Throws<PlayerException>(() => PlayerStart.RequireNoEngineVariables(host, variables));
            Assert.Equal(PlayerRefusal.EngineVariableSet, refusal.Reason);
            Assert.Equal(names, refusal.Variables);
            string advice = PlayerAdvice.For(refusal);
            Assert.All(names, name => Assert.Contains("Env:" + name, advice));
        }
    }

    [Theory]
    [InlineData("--window-host", null)]
    [InlineData("--window-host", "native")]
    [InlineData("--profile", "other")]
    [InlineData("--player-sha256", null)]
    public void AnArgumentThatIsMissingOrUnknownIsNamed(string name, string? value)
    {
        List<string> Arguments(string? changed) => [.. new (string Name, string? Value)[]
        {
            ("--profile", "hardware"), ("--window-host", "stock"), ("--engine-commit", "c"), ("--native-package", "n"),
            ("--package-sha256", "p"), ("--manifest-sha256", "m"), ("--player-sha256", "h"),
        }.SelectMany(pair => pair.Name != name ? [pair.Name, pair.Value!] : changed is null ? (string[])[] : [name, changed])];

        PlayerStart.Parse([.. Arguments(name switch { "--window-host" => "sdl", "--profile" => "hosted-lavapipe", _ => "h" })]);
        var refusal = Assert.Throws<PlayerException>(() => PlayerStart.Parse([.. Arguments(value)]));

        Assert.Equal((PlayerRefusal.Arguments, name), (refusal.Reason, refusal.Subject));
    }

    // The suite evidence compares listed and executed cases, so a row holds only values that xUnit can list one by one.
    [Theory]
    [InlineData("name instead of UUID", PlayerRefusal.AdapterKey)]
    [InlineData("no driver UUID", PlayerRefusal.DriverUuid)]
    [InlineData("no Win32 surface", PlayerRefusal.InstanceFeatures)]
    [InlineData("driver version 0", PlayerRefusal.DriverVersion)]
    [InlineData("no driver ID", PlayerRefusal.FeatureFloor)]
    [InlineData("no present queue", PlayerRefusal.FeatureFloor)]
    public void ADriverTheReceiptCheckWouldRefuseEndsTheRunAtItsStart(string change, PlayerRefusal reason)
    {
        var known = Adapter.Vulkan!;
        var presentation = known.Presentation!;
        var vulkan = change switch
        {
            "name instead of UUID" => known with { AdapterKey = "name:GPU" },
            "no driver UUID" => known with { Presentation = presentation with { DriverUuid = null } },
            "no Win32 surface" => known with { Presentation = presentation with { InstanceFeatures = 1 } },
            "driver version 0" => known with { Driver = "VkPhysicalDeviceProperties.driverVersion=0" },
            "no driver ID" => known with { Presentation = presentation with { DriverId = 0 } },
            "no present queue" => known with { Presentation = presentation with { PresentQueue = uint.MaxValue } },
            _ => throw new System.ArgumentOutOfRangeException(nameof(change)),
        };
        PlayerStart.RequireDriverFacts(Adapter, hosted: false);

        var refusal = Assert.Throws<PlayerException>(() => PlayerStart.RequireDriverFacts(Adapter with { Vulkan = vulkan }, hosted: false));

        Assert.Equal(reason, refusal.Reason);
    }

    [Fact]
    public void TheLastLineCarriesTheRefusalBehindAFailedStart()
    {
        var startup = new VulkanStartupRefusal(nameof(VulkanBackendCreationUnsupportedException), VulkanBackendCreationRefusal.MachineUnsupported)
        {
            MissingRequirement = "first\nsecond",
        };

        string line = PlayerAdvice.For(new PlayerException(PlayerRefusal.Startup, "start"), startup);

        Assert.Contains(nameof(VulkanBackendCreationRefusal.MachineUnsupported), line);
        Assert.Contains("first second", line);
        Assert.DoesNotContain('\n', line);
    }

    [Fact]
    public void AWindowHostWithoutTheEngineLibraryGetsTheAdviceOfTheLibrary()
    {
        string Advice(NativeStartupRefusal? cause) => PlayerAdvice.For(new PlayerException(PlayerRefusal.Startup, "start"),
            new WindowStartupRefusal(WindowPlatformFailureReason.BackendUnavailable, cause));

        Assert.Contains("khaoz_native.dll", Advice(new(NativeStartupReason.LoadFailed, "win-x64", 1, null)));
        Assert.DoesNotContain("khaoz_native.dll", Advice(null));
    }

    static SortedDictionary<string, string> Read(params (string Name, string? Value)[] variables)
    {
        var environment = new Hashtable();
        foreach (var (name, value) in variables)
            if (value is not null) environment[name] = value;
        return PlayerStart.Variables(environment);
    }
}
