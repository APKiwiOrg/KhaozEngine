using System.Text.RegularExpressions;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class WaterOpticsQuotientText
{
    internal static void Verify(string divide, string round)
    {
        Assert.Matches(
            @"uint(?<q>sig_\d+)=0;.*?uint(?<shift>sig_\d+)=\k<q><<1;" +
            @"uint(?<reduced>remainder_\d+);if\((?<r>remainder_\d+)>=(?<d>divisor_\d+)\)\{" +
            @"uint(?<bit>sig_\d+)=\k<shift>\|1;\k<reduced>=\k<r>-\k<d>;\k<q>=\k<bit>;\}" +
            @"else\{\k<reduced>=\k<r>;\k<q>=\k<shift>;\}" +
            @"if\((?<index>bit_\d+)!=26\)\{\k<r>=\k<reduced><<1;\}else\{\k<r>=\k<reduced>;\}" +
            @"\k<index>=\k<index>\+1;\}if\(\k<r>!=0\)\{\k<q>=\k<q>\|1;\}" +
            @"returnopticsRound_\d+\(sign_\d+,exponent_\d+,\k<q>\);", divide);
        Assert.Matches(
            @"if\((?<exponent>exponent_\d+)<=0\)\{(?<packed>m_\d+)=opticsJam_\d+\((?<input>sig_\d+),1-\k<exponent>\);" +
            @".*?else\{\k<packed>=\k<input>;[^}]+\}" +
            @"uint(?<tail>tail_\d+)=\k<packed>&7;uint(?<mantissa>m_\d+)=\k<packed>>>3;" +
            @".*?if\(\k<tail>>4\)\{(?<up>_S\d+)=true;\}" +
            @".*?if\(\k<tail>==4\)\{\k<up>=\(\k<mantissa>&1\)!=0;\}" +
            @".*?if\(\k<up>\)\{\k<packed>=\k<mantissa>\+1;\}else\{\k<packed>=\k<mantissa>;\}" +
            @".*?return\(sign_\d+\|\(uint\(\w+\)<<23\)\)\|\(\k<packed>&8388607\);", round);
    }
}
