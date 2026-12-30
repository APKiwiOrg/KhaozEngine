using System;
using System.Linq;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public sealed class RouteCalibrationWeightsTests
{
    [Fact]
    public void TheMinimumQuotaCoversTheLargestOperationOfEitherSearch()
    {
        int largest = Enum.GetValues<PathWorkKind>()
            .Where(kind => kind <= PathWorkKind.Copy)
            .Max(CalibrationWork.WeightOf);

        // A native ground operation costs up to seven units, above the largest of the grid search.
        Assert.Equal(7, PathWorkWeights.Largest);
        Assert.True(largest <= PathWorkWeights.Largest);
    }
}
