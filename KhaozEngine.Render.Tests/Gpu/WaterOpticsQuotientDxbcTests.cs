using System;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class WaterOpticsQuotientDxbcTests
{
    const string Shift = "ishl r0.xy, r0.xyzw, l(1, 1, 0, 0)";
    const string SlotWrite = "movc r5.w, r8.x, r3.x, r5.w";
    const string Listing = """
        ps_5_0
        loop
          ige r6.y, r6.x, l(23)
          breakc_nz r6.y
          mov r9.x, r5.w
          loop
            ige r7.y, r7.x, l(27)
            breakc_nz r7.y
            uge r3.z, r0.x, r3.w
            iadd r4.x, -r3.w, r0.x
            movc r0.x, r3.z, r4.x, r0.x
            ishl r0.xy, r0.xyzw, l(1, 1, 0, 0)
            and r3.z, r3.z, l(1)
            or r0.y, r0.y, r3.z
            iadd r7.x, r7.x, l(1)
          endloop
          ine r3.z, r0.x, l(0)
          and r3.z, r3.z, l(1)
          or r3.z, r0.y, r3.z
          and r4.x, r3.z, l(7)
          ushr r4.y, r3.z, l(3)
          ult r4.z, l(4), r4.x
          ieq r4.x, r4.x, l(4)
          and r4.w, r4.y, l(1)
          and r4.x, r4.x, r4.w
          or r4.x, r4.x, r4.z
          iadd r4.y, r4.y, r4.x
          and r3.x, r4.y, l(0x007fffff)
          or r3.x, r3.x, r2.x
          movc r5.w, r8.x, r3.x, r5.w
          iadd r6.x, r6.x, l(1)
        endloop
        """;

    [Theory]
    [InlineData(SlotWrite, SlotWrite + "\n  mov r5.w, l(0)")]
    [InlineData(SlotWrite, SlotWrite + "\n  if_nz r8.x\n    mov r5.w, l(0)\n  endif")]
    [InlineData(SlotWrite, "movc r5.z, r8.x, r3.x, r5.z")]
    [InlineData(Shift, "ishl r0.xy, r0.xyzw, l(1, 2, 0, 0)")]
    public void RejectsBrokenQuotientRegisterFlow(string original, string replacement)
    {
        string fixture = NormalizeFixture(Listing);
        WaterOpticsQuotientDxbc.Verify(fixture);
        string mutant = ReplaceSequence(fixture, original, replacement);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WaterOpticsQuotientDxbc.Verify(mutant));
    }

    [Fact]
    public void QuotientMutationChangesOnlyItsLaneInAPackedShift()
    {
        string fixture = NormalizeFixture(Listing);
        string expected = ReplaceSequence(fixture, Shift, "ishl r0.xy, r0.xyzw, l(1, 2, 0, 0)");
        Assert.Equal(expected, WaterOpticsQuotientDxbc.WithTwoBitShift(fixture));
    }

    [Theory]
    [InlineData("iadd r0.y, r0.y, r0.y\n    or r0.y, r0.y, r3.z", false)]
    [InlineData("imad r0.y, r0.y, l(2), r3.z", false)]
    [InlineData("bfi r0.y, l(31), l(1), r0.y, r3.z", false)]
    [InlineData("imad r0.y, r0.y, l(2), r3.z", true)]
    public void AcceptsAnEquivalentQuotientDoubling(string update, bool crlf)
    {
        string fixture = NormalizeFixture(crlf ? Listing.ReplaceLineEndings("\r\n") : Listing);
        string shader = ReplaceSequence(fixture, Shift + "\n    and r3.z, r3.z, l(1)\n    or r0.y, r0.y, r3.z",
            "ishl r0.x, r0.x, l(1)\n    and r3.z, r3.z, l(1)\n    " + update);
        WaterOpticsQuotientDxbc.Verify(shader);
        string mutant = WaterOpticsQuotientDxbc.WithTwoBitShift(shader);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WaterOpticsQuotientDxbc.Verify(mutant));
    }

    static string NormalizeFixture(string fixture) => fixture.ReplaceLineEndings("\n");

    static string ReplaceSequence(string fixture, string target, string replacement)
    {
        int start = fixture.IndexOf(target, StringComparison.Ordinal);
        Assert.True(start >= 0, $"DXBC mutation target was not found: {target}");
        int end = start + target.Length;
        Assert.Equal(-1, fixture.IndexOf(target, end, StringComparison.Ordinal));
        Assert.NotEqual(target, replacement);
        return fixture[..start] + replacement + fixture[end..];
    }

    [Fact]
    public void HostedFxcQuotientReachesIndexedInterpolationSlots()
    {
        WaterOpticsQuotientDxbc.RejectCorruptedQuotient(HostedListing());
    }

    [Theory]
    [InlineData("movc r23.y, r14.x, l(0), r23.y")]
    [InlineData("movc r23.y, r8.w, l(0), r23.y")]
    [InlineData("if_nz r8.w\nmov r23.y, l(0)\nendif")]
    public void RejectsConditionalOverwriteBeforeIndexedSlots(string overwrite)
    {
        const string select = "movc r23.y, r14.x, r11.y, r23.y";
        string mutant = ReplaceSequence(HostedListing(), select, select + "\n" + overwrite);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WaterOpticsQuotientDxbc.Verify(mutant));
    }

    static string HostedListing()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "water-optics-dxbc", "triangle.fxcasm");
        // The log captures the inner loop and the remainder of the interpolation body.
        return "ps_5_0\nloop\n" + NormalizeFixture(File.ReadAllText(path)) + "endloop\n";
    }
}
