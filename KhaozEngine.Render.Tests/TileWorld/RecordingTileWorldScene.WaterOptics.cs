using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class RecordingTileWorldScene
{
    readonly Guid _opticsOwner = Guid.NewGuid();
    int _opticsIndex;
    /// <summary>Live triangle fields, the only kind the TileWorld optics capability can upload.</summary>
    public Dictionary<WaterOpticsHandle, WaterOpticsTriangleField> TriangleFields { get; } = new();
    public List<WaterOpticsHandle> TriangleLoads { get; } = new();
    public List<WaterOpticsHandle> OpticalUnloads { get; } = new();
    public float OpticalPadding { get; set; }
    /// <summary>One-based upload ordinal that throws, uploading nothing.</summary>
    public int ThrowOnOpticalLoad { get; set; }
    /// <summary>One-based ordinal, counted like <see cref="ThrowOnOpticalLoad"/>, whose upload the backend refuses
    /// with <see cref="WaterOpticsSurfaceException"/> before allocating.</summary>
    public int RefuseSurfaceOnOpticalLoad { get; set; }
    public Action? BeforeOpticalLoad { get; set; }
    /// <summary>One-based release ordinal that throws after it freed the field.</summary>
    public int ThrowOnOpticalUnload { get; set; }

    public WaterOpticsHandle LoadWaterOpticsTriangles(WaterOpticsTriangleField field)
    {
        WaterOpticsHandle handle = NextOpticalHandle();
        TriangleFields.Add(handle, field);
        TriangleLoads.Add(handle);
        return handle;
    }

    WaterOpticsHandle NextOpticalHandle()
    {
        BeforeOpticalLoad?.Invoke();
        int ordinal = TriangleLoads.Count + 1;
        if (ordinal == ThrowOnOpticalLoad) throw new InvalidOperationException("Refused optical upload.");
        if (ordinal == RefuseSurfaceOnOpticalLoad)
            throw new WaterOpticsSurfaceException(WaterOpticsSurfaceFailure.UnrepresentableSurface,
                "Refused optical scalar.");
        return new WaterOpticsHandle(_opticsOwner, _opticsIndex++, 1);
    }

    public void UnloadWaterOpticsField(WaterOpticsHandle handle)
    {
        if (!TriangleFields.Remove(handle))
            throw new ArgumentException("Stale optical handle.", nameof(handle));
        OpticalUnloads.Add(handle);
        if (OpticalUnloads.Count == ThrowOnOpticalUnload) throw new InvalidOperationException("Refused optical release.");
    }

    /// <summary>The reason an FFT look is refused. The shipped scene reports
    /// <see cref="WaterOpticsSurfaceFailure.UncertifiedDisplacement"/>.</summary>
    public WaterOpticsSurfaceFailure PaddingRefusal { get; set; } = WaterOpticsSurfaceFailure.UncertifiedDisplacement;

    /// <summary>The scene's own water settings. Once set, the padding, the resolved look and the refusal of a plane
    /// whose field is too narrow come from them and the plane's look, as in the shipped scene.</summary>
    public WaterSettings? Water { get; set; }

    WaterSettings Effective(WaterLook? look) => look?.ResolveInto(new WaterSettings(), Water ?? new WaterSettings()) ?? Water ?? new WaterSettings();

    /// <summary>Refuses an FFT look like the shipped scene. Without <see cref="Water"/> only the look counts.</summary>
    public bool TryGetWaterOpticsPadding(WaterLook? look, out float padding, out WaterOpticsSurfaceFailure reason)
    {
        bool certified;
        if (Water is null)
        {
            certified = look?.WaveSource != WaterWaveSource.FftOcean;
            padding = certified ? OpticalPadding : 0f;
        }
        else certified = WaterOpticsCoverage.TryPadding(Effective(look), out padding);
        reason = certified ? default : PaddingRefusal;
        return certified;
    }

    public bool TryResolveWaterLook(WaterLook? look, WaterLook into)
    {
        into.CopyFrom(Effective(look));
        return true;
    }

    void RequireCoverage(in WaterPlane plane)
    {
        if (Water is not null && plane.Optics.IsBound)
            WaterOpticsCoverage.Validate(plane, Effective(plane.Look), new WaterOpticsPayload(TriangleFields[plane.Optics.Field]));
    }
}
