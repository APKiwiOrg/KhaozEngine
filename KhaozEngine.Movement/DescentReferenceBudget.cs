using System;

namespace KhaozEngine.Movement;

/// <summary>Represented reference limits for drifted evidence, separate from the layer cell budget.</summary>
internal static class DescentReferenceBudget
{
    /// <summary>The aggregate allowance per layer cell. The Movement README records the measurement behind it.</summary>
    internal const int ReferencesPerLayerCell = 8;
    internal const int ReferenceBytes = 16;

    internal static long Maximum(PhysicsNavBakeOptions options) =>
        Math.Min((long)options.MaxLayerCells * ReferencesPerLayerCell, Array.MaxLength);

    /// <summary>One column holds at most the layer cell budget, so its candidate and pairwise proof work stays inside the exact path's bound.</summary>
    internal static bool Fits(PhysicsNavBakeOptions options, long total, int column) =>
        column <= options.MaxLayerCells && total <= Maximum(options);

    internal static void Require(PhysicsNavBakeOptions options, ReadOnlySpan<int> starts, DescentCaptureIndexBudget bytes)
    {
        for (int cell = 0; cell + 1 < starts.Length; cell++)
            if (!Fits(options, starts[cell + 1], starts[cell + 1] - starts[cell]))
                throw new PhysicsNavDescentEvidenceException(PhysicsNavDescentEvidenceReason.CapacityExceeded,
                    KhaozEngine.Physics.PhysicsEvidenceStatus.CapacityExceeded);
        bytes.CompleteReferenceReservation(starts.Length == 0 ? 0 : starts[^1]);
    }
}
