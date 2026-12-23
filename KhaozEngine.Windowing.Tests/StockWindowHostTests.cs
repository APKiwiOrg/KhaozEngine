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

        Assert.Equal(AppWindow.SelectsNativeProvider(null) ? "sdl" : "silk", stock);
    }

    [Theory]
    [InlineData("native", true)]
    [InlineData("silk", false)]
    public void AnExplicitValueSelectsItsOwnHost(string variable, bool native) =>
        Assert.Equal(native, AppWindow.SelectsNativeProvider(variable));

    static string RepositoryRoot([CallerFilePath] string source = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(source))!;
}
