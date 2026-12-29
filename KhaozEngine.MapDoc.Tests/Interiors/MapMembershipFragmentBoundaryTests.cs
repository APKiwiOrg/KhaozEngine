using System;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Interiors;

public sealed class MapMembershipFragmentBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UncoveredReplacement_AdmitsOldAndNewStorageBeforeAllocationAndSettlesAtLastUse(bool replacing)
    {
        Check(true); Check(false);
        void Check(bool accepted)
        {
            // Both cuts leave a four-vertex polygon. Its bounds and list row stay live while the next cut runs.
            const long rows = 128 + 384, clip = 4 * (384 + 256 * (4 + 4)), retained = rows + 256 * 4;
            long oldBytes = replacing ? retained : rows;
            long threshold = oldBytes + rows + clip;
            var work = new MapPrismFragmentWork();
            var admission = new MapSceneAdmission(new(MaxPreparedBytes: 1000000));
            using var prior = admission.Workspace(); prior.Reserve(100);
            using var receipt = prior.Transfer(100);
            using var validation = new MapPrismValidationWorkspace(admission, new MapRoofPreparationCounts(), 0);
            using var window = admission.LimitPreparation(accepted ? threshold : threshold - 1, "FragmentWindow", 50);
            using var interval = admission.ObservePeak();
            int entered = 0;
            using (var fragments = new MapPrismUncoveredFragments(Square))
            {
                if (replacing) fragments.Subtract(Half, MapWaterPolygons.Bounds.Of(Half), work);
                Assert.Equal(32768 + oldBytes, admission.WorkspaceBytes);
                admission.AllocationAdmitted = increment =>
                {
                    if (increment != clip) return;
                    entered++;
                    Assert.Equal(32768 + threshold, admission.WorkspaceBytes);
                };
                var cut = replacing ? Lower : Half;
                var error = Record.Exception(() => fragments.Subtract(cut, MapWaterPolygons.Bounds.Of(cut), work));
                if (accepted)
                {
                    Assert.Null(error);
                    Assert.Equal(1, entered);
                    Assert.Equal(32768 + retained, admission.WorkspaceBytes);
                    Assert.Equal(4, Assert.Single(fragments.Polygons).Count);
                    Assert.Equal(32868 + threshold, interval.Counts.Root.AdmittedPeakBytes);
                }
                else
                {
                    var refusal = Assert.IsType<MapSceneCapacityException>(error);
                    Assert.Equal(new MapSceneCapacity("FragmentWindow", 50 + threshold, 50 + threshold - 1), refusal.Capacity);
                    Assert.Equal(0, entered);
                    Assert.Equal(32868 + threshold, interval.Counts.Root.RefusedBytes);
                    Assert.Equal(32768 + oldBytes, admission.WorkspaceBytes);
                    Assert.Single(fragments.Polygons);
                }
            }
            Assert.Equal(32768, admission.WorkspaceBytes);
            Assert.Equal(100, admission.RetainedBytes);
        }
    }
    static MapWideXz P(int x, int z) => MapWideXz.From(new(new(x, 2), new(z, 2)));
    static MapWideXz[] Square => [P(0, 0), P(2, 0), P(2, 2), P(0, 2)];
    static MapWideXz[] Half => [P(0, 0), P(1, 0), P(1, 2), P(0, 2)];
    static MapWideXz[] Lower => [P(0, 0), P(2, 0), P(2, 1), P(0, 1)];
}
