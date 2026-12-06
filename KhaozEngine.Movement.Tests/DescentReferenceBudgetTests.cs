using System.Linq;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class DescentReferenceBudgetTests
{
    const int LayerCells = 9, Cells = 9;

    // T-6. Drifted evidence admits eight references per layer cell in aggregate and one layer-cell budget per column.
    [Theory]
    [InlineData(8, 0, true)]
    [InlineData(8, 1, false)]
    [InlineData(1, 9, false)]
    [InlineData(1, 8, true)]
    public void DriftedEvidenceEnforcesItsAggregateAndColumnReferenceBudgets(int perColumn, int extraInFirstColumn, bool accepted)
    {
        var options = new PhysicsNavBakeOptions(0, 0, 3, 3, 1, 10, 14, 0.75f, Cells, LayerCells);
        var face = new DescentFace(new("installed/test", 0, 0), new("world", "solid"), false, PhysicsEvidenceKind.Triangle,
            [new(0, 0, 0), new(0, 0, 1), new(1, 0, 0)], default, 0, 0);
        int[] counts = Enumerable.Repeat(perColumn, Cells).ToArray();
        counts[0] += extraInFirstColumn;
        var starts = new int[Cells + 1];
        for (int cell = 0; cell < Cells; cell++) starts[cell + 1] = starts[cell] + counts[cell];
        var references = new DescentColumnFace[starts[^1]];
        var coverage = Enumerable.Repeat(DescentCoverage.Complete, Cells).ToArray();

        PhysicsNavDescentEvidence Build(bool drifted) =>
            new(options, 3, 3, [face], starts, references, coverage, [], [[]], null, drifted);

        Assert.Equal(starts[^1], Build(drifted: false).ReferenceCount);
        if (accepted)
        {
            Assert.Equal(starts[^1], Build(drifted: true).ReferenceCount);
            return;
        }
        var refusal = Assert.Throws<PhysicsNavDescentEvidenceException>(() => Build(drifted: true));
        Assert.Equal(PhysicsNavDescentEvidenceReason.CapacityExceeded, refusal.Reason);
    }
}
