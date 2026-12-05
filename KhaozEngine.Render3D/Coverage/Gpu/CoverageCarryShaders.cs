using System;
using System.Collections.Generic;

namespace KhaozEngine.Render3D;

internal readonly record struct CoverageCarryKernel(string Name, string ProgramId);

/// <summary>The stable ordinal roster for the five compute dispatches.</summary>
internal static class CoverageCarryShaders
{
    internal const int StageCount = 5;
    internal static IReadOnlyList<CoverageCarryKernel> Kernels { get; } = Array.AsReadOnly(new[]
    {
        new CoverageCarryKernel("CoverageCarrySkin", "coverage.carry-skin"),
        new CoverageCarryKernel("CoverageCarryTransport", "coverage.carry-transport"),
        new CoverageCarryKernel("CoverageCarryBasis", "coverage.carry-basis"),
        new CoverageCarryKernel("CoverageCarryGather", "coverage.carry-gather"),
        new CoverageCarryKernel("CoverageCarryPublish", "coverage.carry-publish"),
    });
}
