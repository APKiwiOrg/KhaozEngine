using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipPartLimitTests
{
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
