using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The frames of one authored view. Each of them fails when it proves a bed, draws two looks or draws water
/// over ground that is not on the screen.</summary>
internal sealed class WaterFrames
{
    readonly TileWorldView _view;
    readonly RecordingTileWorldScene _scene;
    readonly ManualTileBuildDispatcher _dispatcher;
    readonly Vector3 _focus;
    bool _mayProve, _provedInFrame;

    public WaterFrames(TileWorldView view, RecordingTileWorldScene scene, ManualTileBuildDispatcher dispatcher, Vector3 focus)
    {
        (_view, _scene, _dispatcher, _focus) = (view, scene, dispatcher, focus);
        view.OnWaterProof = () =>
        {
            if (_mayProve) Proofs++;
            else _provedInFrame = true;
        };
    }

    public int Proofs { get; private set; }

    public WaterPlane[] Draw()
    {
        _scene.ClearFrame();
        _scene.ClearWater();
        _view.Draw(_focus);
        Assert.False(_provedInFrame);
        foreach (RegionCoord region in _view.LoadedRegions)
            for (int plane = 0; plane < 2; plane++)
                foreach (TileGroundSurfaceId source in _view.WaterSourcesOf(region, plane))
                    Assert.Equal(source, _view.AcceptedGroundSurface(source.Region, source.Plane)?.Id);
        WaterPlane[] planes = _scene.WaterDraws.ToArray();
        Assert.InRange(planes.Select(plane => plane.Look).Distinct().Count(), 0, 1);
        return planes;
    }

    /// <summary>The worker's turn.</summary>
    public void Work() => Call(_dispatcher.RunAll);

    /// <summary>A call outside the frames, which may prove.</summary>
    public void Call(Action call)
    {
        _mayProve = true;
        try { call(); }
        finally { _mayProve = false; }
    }

    public WaterPlane[] Settle(int frames = 24)
    {
        WaterPlane[] planes = Draw();
        // What the last result left to do shows in the frame after it.
        int quiet = 0;
        for (int frame = 0; frame < frames && quiet < 2; frame++)
        {
            Work();
            planes = Draw();
            quiet = _view.TrackedProfileBuilds == 0 ? quiet + 1 : 0;
        }
        Assert.Equal(2, quiet);
        return planes;
    }
}
