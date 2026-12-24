using System;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    WaterOpticsPayload ResolveWaterOptics(WaterOpticsHandle field) =>
        _nativeRenderer?.Assets.OpticsPayload(field) ?? _water.Optics.Resolve(field).Payload;

    internal bool ReadNativeBathymetry(Span<byte> destination) =>
        _nativeRenderer?.Assets.ReadBathymetry(destination) ?? false;

    internal void ReadNativeWaterOptics(WaterOpticsHandle field, Span<byte> destination) =>
        (_nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first."))
        .Assets.ReadOptics(field, destination);
}
