using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipPartLimitTests
{
    [Theory]
    [InlineData(8_388_607, true)]
    [InlineData(8_388_608, false)]
    [InlineData(8_388_612, false)]
    public void CellTestAdmissionIsInclusive(long tested, bool admitted)
    {
        if (admitted)
        {
            MapMembershipWorkLimit.ChargeCellTest(ref tested);
            Assert.Equal(8_388_608, tested);
            return;
        }

        long next = tested + 1;
        var failure = Assert.Throws<MapDocumentException>(() => MapMembershipWorkLimit.ChargeCellTest(ref tested));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, failure.Reason);
        Assert.Equal("MaxMembershipCellTests", failure.Budget);
        Assert.Equal(next, failure.ActualCount);
        Assert.Equal(8_388_608L, failure.Limit);
    }

    [Theory]
    [InlineData(4095, true)]
    [InlineData(4096, false)]
    [InlineData(4100, false)]
    public void PointAdmissionCountsActualPartsWithEitherScratch(int existing, bool admitted)
    {
        foreach (bool canGrow in new[] { false, true })
        {
            var scratch = new MapMembershipPointScratch(8192, 0, canGrow) { RawCount = existing };
            if (admitted)
            {
                scratch.EnsureRawCapacity();
                continue;
            }

            var failure = Assert.Throws<MapDocumentException>(scratch.EnsureRawCapacity);
            Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, failure.Reason);
            Assert.Equal("MaxMembershipParts", failure.Budget);
            Assert.Equal(existing + 1L, failure.ActualCount);
            Assert.Equal(4096L, failure.Limit);
        }
    }
}
