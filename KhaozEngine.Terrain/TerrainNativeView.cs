using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Terrain;

internal enum TerrainRendererLeaseRefusal
{
    None,
    CustomFeatures,
    MalformedSculpt,
}

internal sealed class TerrainNativeView
{
    private readonly object _writer = new();
    private readonly TerrainNativeConfiguration _config;
    private readonly TerrainDocumentHandle _document;
    private volatile PublishedState _state;
    private (TerrainNativeConfiguration.NativeConfiguration? Config, bool RequiresManagedSampling) _documentConfig;
    private TerrainSculpt? _documentSculpt;

    private sealed record PublishedState(TerrainNativeConfiguration.Publication Configuration,
        TerrainSculpt? Sculpt, TerrainSculpt? NativeSculpt, TerrainVersionHandle Version,
        TerrainRendererLeaseRefusal RendererRefusal)
    {
        internal bool RequiresManagedSampling => RendererRefusal != TerrainRendererLeaseRefusal.None;
    }

    internal TerrainNativeView(TerrainConfig config, TerrainSculpt? sculpt)
    {
        _config = new(config);
        _document = TerrainDocumentHandle.Create();
        try
        {
            TerrainSculpt? initial = NonemptySculpt(sculpt);
            TerrainSculpt? native = initial?.HasUninitializedTiles == true ? null : initial;
            _state = CreateState(null, _config.Capture(null), initial, native);
        }
        catch
        {
            _document.Dispose();
            throw;
        }
    }

    internal TerrainStoreHandle.BorrowedToken BorrowDocumentForTests() => _document.Borrow();

    internal void SetSculpt(TerrainSculpt? sculpt, Action? beforePublication = null, Action? afterNativePublication = null)
    {
        TerrainSculpt? next = NonemptySculpt(sculpt);
        if (ReferenceEquals(_state.Sculpt, next))
            return;

        lock (_writer)
        {
            PublishedState previous = _state;
            if (ReferenceEquals(previous.Sculpt, next))
                return;

            beforePublication?.Invoke();
            // Keep the last valid native version when a legacy tile must fail on managed lookup.
            TerrainSculpt? native = next?.HasUninitializedTiles == true ? previous.NativeSculpt : next;
            Publish(previous, CreateState(previous, previous.Configuration, next, native, afterNativePublication));
        }
    }

    internal TerrainNativeRead Read()
    {
        while (true)
        {
            PublishedState state = Prepare();
            if (state.Version.TryBorrow(out var version))
                return new(version, state.Configuration.Features, state.Sculpt, state.RequiresManagedSampling);
        }
    }

    internal bool TryAcquireRendererLease(out TerrainStoreHandle.BorrowedToken lease, out TerrainRendererLeaseRefusal refusal)
    {
        while (true)
        {
            PublishedState state = Prepare();
            refusal = state.RendererRefusal;
            if (state.RequiresManagedSampling)
            {
                lease = default;
                return false;
            }

            if (state.Version.TryBorrow(out lease))
                return true;
        }
    }

    internal khaoz_terrain_field_sample Sample(float x, float z, khaoz_terrain_field_channels channels)
    {
        using var read = Read();
        return read.Sample(x, z, channels);
    }

    private PublishedState Prepare()
    {
        PublishedState state = _state;
        if (_config.IsCurrent(state.Configuration))
            return state;

        lock (_writer)
        {
            state = _state;
            var configuration = _config.Capture(state.Configuration);
            if (ReferenceEquals(configuration, state.Configuration))
                return state;

            return Publish(state, CreateState(state, configuration, state.Sculpt, state.NativeSculpt));
        }
    }

    private PublishedState CreateState(PublishedState? previous, TerrainNativeConfiguration.Publication config,
        TerrainSculpt? sculpt, TerrainSculpt? native, Action? afterNativePublication = null)
    {
        TerrainRendererLeaseRefusal refusal = config.HasExtensions
            ? TerrainRendererLeaseRefusal.CustomFeatures
            : ReferenceEquals(sculpt, native) ? TerrainRendererLeaseRefusal.None : TerrainRendererLeaseRefusal.MalformedSculpt;
        var nativeConfig = (Config: config.Native, RequiresManagedSampling: refusal != TerrainRendererLeaseRefusal.None);
        bool updateConfig = _documentConfig != nativeConfig;
        bool updateSculpt = !ReferenceEquals(_documentSculpt, native);
        if (previous is not null && !updateConfig && !updateSculpt &&
            ReferenceEquals(previous.Configuration.Native, config.Native) && ReferenceEquals(previous.NativeSculpt, native) &&
            previous.RequiresManagedSampling == nativeConfig.RequiresManagedSampling)
        {
            afterNativePublication?.Invoke();
            return new(config, sculpt, native, previous.Version, refusal);
        }

        var version = new TerrainVersionHandle();
        var next = new PublishedState(config, sculpt, native, version, refusal);
        try
        {
            using var document = _document.Borrow();
            // Mark partial snapshots before sculpt changes and admit native reads only after repair.
            if (nativeConfig.RequiresManagedSampling)
                PublishConfig(document.Token);
            if (updateSculpt)
            {
                TerrainNativeSculptPatch.Publish(document.Token, _documentSculpt, native);
                _documentSculpt = native;
            }
            if (!nativeConfig.RequiresManagedSampling)
                PublishConfig(document.Token);
            afterNativePublication?.Invoke();
            version.Capture(document.Token);
            return next;
        }
        catch
        {
            version.Dispose();
            throw;
        }

        void PublishConfig(ulong token)
        {
            if (!updateConfig)
                return;

            config.Native.Publish(token, nativeConfig.RequiresManagedSampling);
            _documentConfig = nativeConfig;
        }
    }

    private PublishedState Publish(PublishedState previous, PublishedState next)
    {
        _state = next;
        if (!ReferenceEquals(previous.Version, next.Version))
            previous.Version.Dispose();
        return next;
    }

    private static TerrainSculpt? NonemptySculpt(TerrainSculpt? sculpt) => sculpt is { IsEmpty: false } ? sculpt : null;

    internal static khaoz_terrain_vec3 ToNative(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };

    internal static Vector3 ToManaged(khaoz_terrain_vec3 value) => new(value.x, value.y, value.z);

    internal static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"Native terrain operation returned {(khaoz_status_code)status}.");
    }
}
