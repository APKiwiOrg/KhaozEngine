using KhaozEngine.Probes.MetalWindow;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public class CocoaSmokeSettleTests
{
    static readonly CocoaPresentationState Foreground = new(8194, 1, 1, 1, 1, 1, AppActive: 1, KeyWindow: 1, WindowVisible: 1);

    [Theory]
    [InlineData("occlusionVisible")]
    [InlineData("windowVisible")]
    [InlineData("hasScreen")]
    [InlineData("appActive")]
    [InlineData("keyWindow")]
    public void ASettleFrameWaitsForEveryStateGateThreeRequires(string missing)
    {
        Assert.True(Foreground.QualifiesSettle);
        Assert.False((missing switch
        {
            "occlusionVisible" => Foreground with { OcclusionVisible = 0 },
            "windowVisible" => Foreground with { WindowVisible = 0 },
            "hasScreen" => Foreground with { HasScreen = 0 },
            "appActive" => Foreground with { AppActive = 0 },
            _ => Foreground with { KeyWindow = 0 },
        }).QualifiesSettle);
    }
}
