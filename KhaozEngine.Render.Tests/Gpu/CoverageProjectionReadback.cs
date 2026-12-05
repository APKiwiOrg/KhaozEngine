using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal enum CoverageProjectionRoute { Cascade, CascadeDissolve, Model, Motion, Outline, Point, PointDissolve }

internal static class CoverageProjectionReadback
{
    internal static GpuShaderStageCode Fragment(CoverageProjectionRoute route)
    {
        string variant = route switch
        {
            CoverageProjectionRoute.Cascade => "cascade",
            CoverageProjectionRoute.CascadeDissolve => "cascade-dissolve",
            CoverageProjectionRoute.Model => "model",
            CoverageProjectionRoute.Motion => "motion",
            CoverageProjectionRoute.Outline => "outline",
            CoverageProjectionRoute.Point => "point",
            CoverageProjectionRoute.PointDissolve => "point-dissolve",
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        return GpuShaderBundle.FromAssembly(typeof(CoverageProjectionReadback).Assembly)
            .Get("coverageProjectionProbe.projection", variant).Fragment;
    }
}
