using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public class StockWindowHostTests
{
    [Fact]
    public void GateThreeQualifiesTheHostAnUnsetVariableSelects()
    {
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "scripts", "packed_gpu_window.py"));
        string stock = Regex.Match(script, "^STOCK_HOST = \"(\\w+)\"", RegexOptions.Multiline).Groups[1].Value;

        Assert.Equal(WindowHostChoice.From(null, "win-x64").Host == WindowHost.Sdl ? "sdl" : "silk", stock);
    }

    [Theory]
    [InlineData("native", true)]
    [InlineData(" Native\t", true)]
    [InlineData("silk", false)]
    [InlineData("SILK ", false)]
    public void AnExplicitValueSelectsItsOwnHost(string variable, bool native)
    {
        var (host, other) = native ? (WindowHost.Sdl, WindowHost.Silk) : (WindowHost.Silk, WindowHost.Sdl);

        Assert.Equal(host, WindowHostChoice.From(variable, "win-x64", stock: other).Host);
        Assert.Equal(host, WindowHostChoice.From(variable, null, stock: other).Host);
    }

    [Theory]
    [InlineData("win-x64", true)]
    [InlineData("linux-x64", true)]
    [InlineData("linux-arm64", true)]
    [InlineData("osx-arm64", true)]
    [InlineData("win-arm64", false)]
    [InlineData("osx-x64", false)]
    [InlineData(null, false)]
    public void AnUnsetVariableTakesTheStockHostWhereTheNativeLibraryShips(string? rid, bool ships)
    {
        Assert.Equal(ships ? WindowHost.Sdl : WindowHost.Silk, WindowHostChoice.From(null, rid, WindowHost.Sdl).Host);
        Assert.Equal(ships ? WindowHost.Sdl : WindowHost.Silk, WindowHostChoice.From(" ", rid, WindowHost.Sdl).Host);
        Assert.Equal(WindowHost.Silk, WindowHostChoice.From(null, rid, WindowHost.Silk).Host);
    }

    [Theory]
    [InlineData("sdl")]
    [InlineData(" glfw ")]
    public void AnyOtherValueIsRefusedAsItWasGiven(string variable)
    {
        var choice = WindowHostChoice.From(variable, "win-x64");

        Assert.Null(choice.Host);
        var refusal = Assert.Throws<NativeWindowException>(() => choice.Require());
        Assert.Equal(WindowPlatformFailureReason.UnknownProvider, refusal.Reason);
        Assert.Equal(variable, refusal.RequestedProvider);
        Assert.Null(refusal.BackendFailure);
    }

    static string RepositoryRoot([CallerFilePath] string source = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(source))!;
}
