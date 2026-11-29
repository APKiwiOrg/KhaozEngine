using System;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

internal readonly record struct TemporalReviewLimits(double Error, double? Change, double Temporal,
    double Reference, double ReferenceTolerance);

internal static partial class TemporalReviewBaseline
{
    internal static TemporalReviewLimits ReportLimits(string kind, string name, TemporalHistoryDetail detail)
    {
        if (!TryGetBaseline(TemporalDeviceClass.Name, kind, name, detail, out TemporalReviewFigures before))
            throw new InvalidOperationException("The diagnostic cell has no existing control.");
        return new(Limit(before.Error), kind == "diagonal" ? Limit(before.Change) : null, Limit(before.Temporal),
            before.Reference, ReferenceTolerance);
    }
}
