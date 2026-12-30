namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>Test-only refusals of a finite upgrade script or a missing readiness signal.</summary>
internal enum CatalogScriptRefusal
{
    /// <summary>The draft observation count exceeded the script's bound.</summary>
    ObservationBoundExceeded,
    /// <summary>The producer completed before the requested readiness gate was signalled.</summary>
    RunnerCompletedBeforePhase,
}
