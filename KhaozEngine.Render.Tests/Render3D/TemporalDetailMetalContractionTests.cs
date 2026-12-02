using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class TemporalDetailMetalContractionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fine_preserves_the_frozen_child_contractions(bool fourthChild)
    {
        string msl = Render3DShaderBundle.Get("temporal.detail-resolve").Fragment.Msl;
        Match bounds = Regex.Match(msl,
            @"(?<k>\w+)\s*=\s*min\(\k<k>,\s*(?<r>\w+)\s*/\s*-\s*(?<delta>\w+)\);\s*\}\s*if\s*\(\k<delta>\s*>\s*0\.0f?\)");
        Assert.True(bounds.Success, "The remaining child participates in the retention bound.");
        string r = Regex.Escape(bounds.Groups["r"].Value);
        string k = Regex.Escape(bounds.Groups["k"].Value);
        string delta = Regex.Escape(bounds.Groups["delta"].Value);
        string pattern = fourthChild
            ? @"\.w\s*=\s*\w+\(clamp\(fma\(4\.0f?,\s*" + r + @",\s*-\s*\(\(?\s*(?<stored>\w+)\.x\s*\+\s*\k<stored>\.y\)?\s*\+\s*\k<stored>\.z\)"
            : @"\bfma\(" + k + @",\s*" + delta + @",\s*" + r + @"\)";
        Assert.True(Regex.IsMatch(msl[bounds.Index..], pattern),
            fourthChild ? "The stored fourth child needs the fused remainder." : "The retention bounds need the fused remainder.");
    }
}
