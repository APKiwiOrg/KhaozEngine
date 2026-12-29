using System;
using System.Linq;
using KhaozEngine.Movement;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal sealed class CorpusReachStability(GroundNavigation source, int narrowQuota, int wideQuota) : IDisposable
{
    private readonly CorpusReplay _lower = new(WithReach(source, Math.BitDecrement(source.Footprint.SurfaceReach)),
        narrowQuota, wideQuota);
    private readonly CorpusReplay _upper = new(WithReach(source, Math.BitIncrement(source.Footprint.SurfaceReach)),
        narrowQuota, wideQuota);

    internal void Check(CorpusQuestion question, int index, CorpusAnswer baseline)
    {
        GroundCorpusTests.Compare(question, index, baseline, _lower.Answer(question));
        GroundCorpusTests.Compare(question, index, baseline, _upper.Answer(question));
    }

    private static GroundNavigation WithReach(GroundNavigation source, double reach)
    {
        var footprint = source.Footprint;
        var tuning = source.Identity.Tuning;
        var adjusted = new NavAreaFootprint(footprint.Columns, footprint.Options, tuning, footprint.Areas, reach);
        var navigation = new GroundNavigation(source.Graph, tuning, adjusted, source.Aquatic, source.MaxDropMetres,
            source.AllowTerrainDescents);
        if (source.Terrain is { } terrain)
            navigation.AttachTerrain(terrain.Evidence, source.Graph.Links.Where(l => terrain.Route(l) == ContactDropRoute.Terrain),
                terrain.SlopeCos);
        return navigation;
    }

    public void Dispose()
    {
        _lower.Dispose();
        _upper.Dispose();
    }
}
