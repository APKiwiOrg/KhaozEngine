using System;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    WaterOpticsPayload ResolveWaterOptics(WaterOpticsHandle field) =>
        _nativeRenderer?.Assets.OpticsPayload(field) ?? _water.Optics.Resolve(field).Payload;

    // A field can be unloaded and a look can change after DrawWater accepted the plane.
    void ValidateNativeWaterOptics()
    {
        foreach (ref readonly var plane in CollectionsMarshal.AsSpan(_waterPlanes))
        {
            if (!plane.Optics.IsBound) continue;
            var effective = plane.Look?.ResolveInto(_waterOpticsScratch, Post.Water) ?? Post.Water;
            WaterOpticsCoverage.Validate(plane, effective, ResolveWaterOptics(plane.Optics.Field));
        }
    }

    // The renderer would leave out a plane whose field was unloaded after the preparation.
    void RequireLiveWaterOptics()
    {
        foreach (ref readonly var plane in CollectionsMarshal.AsSpan(_waterPlanes))
            if (plane.Optics.IsBound) _ = ResolveWaterOptics(plane.Optics.Field);
    }

    void PrepareNativeWaterFields(NativeSceneRenderer native, in NativeWater water)
    {
        if (water.HasBathymetry) native.Assets.PrepareBathymetry(Post.Water.Bathymetry!, _retired);
        if (water.HasOcean) native.Assets.PrepareOceanSpectrum(Post.Water.SeaState, _retired);
    }

    internal bool ReadNativeBathymetry(Span<byte> destination) =>
        _nativeRenderer?.Assets.ReadBathymetry(destination) ?? false;

    internal bool ReadNativeOceanSpectrum(Span<byte> destination) =>
        _nativeRenderer?.Assets.ReadOceanSpectrum(destination) ?? false;

    internal void ReadNativeWaterOptics(WaterOpticsHandle field, Span<byte> destination) =>
        (_nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first."))
        .Assets.ReadOptics(field, destination);
}
