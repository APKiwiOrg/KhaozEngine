using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_water_parts;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeWaterCapture
{
    readonly List<khaoz_render_water_surface> _surfaces = [];

    // Bodies of water that light receivers are planes. A bounded surface dims and throws nothing.
    void AddSurface(in BoundedWaterDraw draw, Vector3 origin, WaterSettings scene, in khaoz_render_environment_settings environment)
    {
        var surface = draw.Surface;
        uint look = LookNumber(surface.Look, scene, in environment, out var added);
        if (added is { WaveSource: WaterWaveSource.FftOcean } && scene.GridMode == WaterGridMode.Clipmap) Require(KHAOZ_RENDER_WATER_CLIPMAP);
        var localToRender = new AnchoredRigidTransform(surface.LocalTransform, surface.Anchor).RelativeTo(origin);
        if (!Matrix4x4.Invert(localToRender, out var renderToLocal)) throw new ArgumentException("Water transform is not invertible.");
        var row = new khaoz_render_water_surface
        {
            mesh_key = NativeSceneAssets.MeshKey(surface.Mesh),
            surface_y = localToRender.M42 + draw.LocalSurfaceY * localToRender.M22,
            look = look,
        };
        Write(row.local_to_render, in localToRender);
        Write(row.render_to_local, in renderToLocal);
        _surfaces.Add(row);
    }
}
